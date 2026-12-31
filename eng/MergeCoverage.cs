#!/usr/bin/env dotnet
// Merges the Cobertura reports of several machines into one, writes a summary of it and holds it to a floor.
//
//   dotnet run eng/MergeCoverage.cs -- <folder with *.cobertura.xml> <merged file> [summary file] [options]
//
//   --exclude <pattern>    leave out the source files the pattern names, so a floor covers only what the machines
//                          that made the reports can run; a repository-relative path with * and ?, given once each
//   --min-lines <rate>     fail when less of the lines is covered, as a fraction such as 0.9
//   --min-branches <rate>  the same for the branches
//
// The summary is Markdown, added to the end of its file, or written to the console without one.

#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Xml.Linq;

List<string> paths = [];
List<string> excluded = [];
double? minLines = null;
double? minBranches = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--exclude" when i + 1 < args.Length:
            excluded.Add(args[++i]);
            break;
        case "--min-lines" when i + 1 < args.Length && TryRate(args[i + 1], out double lines):
            minLines = lines;
            i++;
            break;
        case "--min-branches" when i + 1 < args.Length && TryRate(args[i + 1], out double branches):
            minBranches = branches;
            i++;
            break;
        case var path when !path.StartsWith("--", StringComparison.Ordinal):
            paths.Add(path);
            break;
        default:
            Console.Error.WriteLine($"'{args[i]}' is not an option, or its value is missing.");
            return 2;
    }
}

if (paths.Count is not (2 or 3))
{
    Console.Error.WriteLine("Name the folder with the reports and the file to write.");
    return 2;
}

string work = Directory.CreateTempSubdirectory("coverage-").FullName;
try
{
    List<string> reports = [];
    foreach (
        string report in Directory.EnumerateFiles(
            paths[0],
            "*.cobertura.xml",
            SearchOption.AllDirectories
        )
    )
    {
        // A report names the sources by where they were on its machine, and the merge matches files by name.
        var document = XDocument.Load(report);
        foreach (XAttribute file in document.Descendants().Attributes("filename"))
        {
            file.Value = Regex.Replace(
                file.Value.Replace('\\', '/'),
                "^.*?/(?=(?:src|tests|samples)/)",
                ""
            );
        }

        document
            .Descendants("class")
            .Where(type =>
                excluded.Exists(pattern =>
                    FileSystemName.MatchesSimpleExpression(
                        pattern,
                        type.Attribute("filename")!.Value
                    )
                )
            )
            .Remove();

        foreach (XElement source in document.Descendants("source"))
        {
            source.Value = ".";
        }

        string normalized = Path.Combine(work, $"{reports.Count}.cobertura.xml");
        document.Save(normalized);
        reports.Add(normalized);
    }

    if (reports.Count == 0)
    {
        Console.Error.WriteLine($"There are no reports in {paths[0]}.");
        return 1;
    }

    ProcessStartInfo merge = new(
        "dotnet",
        [
            "dnx",
            "dotnet-coverage@18.11.2",
            "--yes",
            "--",
            "merge",
            "--output",
            paths[1],
            "--output-format",
            "cobertura",
            .. reports,
        ]
    );
    ProcessExitStatus merged = await Process.RunAsync(merge);
    if (merged.ExitCode != 0)
    {
        return merged.ExitCode;
    }
}
finally
{
    Directory.Delete(work, recursive: true);
}

XElement total = XDocument.Load(paths[1]).Root!;
if (!total.Descendants("package").Any())
{
    // Nothing measured is below any floor.
    Console.WriteLine("::warning::The coverage reports are empty.");
    return minLines is null && minBranches is null ? 0 : 1;
}

string[] summary =
[
    "### Coverage",
    "",
    "| Metric | Covered | Total | Rate |",
    "| --- | ---: | ---: | ---: |",
    $"| Lines | {total.Attribute("lines-covered")!.Value} | {total.Attribute("lines-valid")!.Value} | {Percent(total, "line-rate")} |",
    $"| Branches | {total.Attribute("branches-covered")!.Value} | {total.Attribute("branches-valid")!.Value} | {Percent(total, "branch-rate")} |",
    "",
    "| Assembly | Lines | Branches |",
    "| --- | ---: | ---: |",
    .. total
        .Descendants("package")
        .OrderBy(static package => package.Attribute("name")!.Value, StringComparer.Ordinal)
        .Select(static package =>
            $"| {package.Attribute("name")!.Value} | {Percent(package, "line-rate")} | {Percent(package, "branch-rate")} |"
        ),
];
if (paths.Count == 3)
{
    await File.AppendAllLinesAsync(paths[2], summary);
}
else
{
    Console.WriteLine(string.Join(Environment.NewLine, summary));
}

if (Rate(total, "line-rate") < minLines || Rate(total, "branch-rate") < minBranches)
{
    Console.WriteLine(
        $"::error::Merged coverage {Percent(total, "line-rate")} lines / {Percent(total, "branch-rate")} branches is below the floor."
    );
    return 1;
}

return 0;

static bool TryRate(string text, out double rate) =>
    double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out rate)
    && rate is >= 0 and <= 1;

static double Rate(XElement element, string name) =>
    double.Parse(element.Attribute(name)!.Value, CultureInfo.InvariantCulture);

static string Percent(XElement element, string name) =>
    Rate(element, name).ToString("P1", CultureInfo.InvariantCulture);
