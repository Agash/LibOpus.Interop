using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace LibOpus.Interop.Ogg;

/// <summary>
/// The comment header of an Ogg Opus stream (RFC 7845 section 5.2): who encoded it, and tags such as <c>TITLE</c> and
/// <c>ARTIST</c>, whose names ignore case and may repeat.
/// </summary>
public sealed class OggOpusTags
{
    private const int MinimumLength = 16;

    /// <summary>Creates a comment header.</summary>
    /// <param name="vendor">What encoded the stream.</param>
    /// <param name="comments">The tags.</param>
    /// <exception cref="ArgumentException">A name is empty or has a character other than printable ASCII without <c>=</c>.</exception>
    public OggOpusTags(string vendor, params IReadOnlyList<KeyValuePair<string, string>> comments)
    {
        ArgumentNullException.ThrowIfNull(vendor);
        ArgumentNullException.ThrowIfNull(comments);
        foreach ((string name, string _) in comments)
        {
            // The Vorbis comment rules RFC 7845 takes over: 0x20 to 0x7D, without the equals sign.
            if (
                name.Length == 0
                || name.AsSpan().ContainsAnyExceptInRange(' ', '}')
                || name.Contains('=', StringComparison.Ordinal)
            )
            {
                throw new ArgumentException(
                    $"\"{name}\" is not the name of a tag.",
                    nameof(comments)
                );
            }
        }

        Vendor = vendor;
        Comments = comments;
    }

    /// <summary>What encoded the stream.</summary>
    public string Vendor { get; }

    /// <summary>The tags, in their order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Comments { get; }

    /// <summary>
    /// The gain that brings the track to the loudness of EBU R 128's -23 LUFS, in Q8 dB units, to add to the header's
    /// output gain; null when the tag is missing or not a number.
    /// </summary>
    public int? TrackGain => Gain("R128_TRACK_GAIN");

    /// <summary>The same for the album.</summary>
    public int? AlbumGain => Gain("R128_ALBUM_GAIN");

    internal int Length =>
        MinimumLength
        + Encoding.UTF8.GetByteCount(Vendor)
        + Comments.Sum(static c => 4 + c.Key.Length + 1 + Encoding.UTF8.GetByteCount(c.Value));

    /// <summary>The values of a tag.</summary>
    /// <param name="name">The name, in any case.</param>
    /// <returns>The values, in their order.</returns>
    public IEnumerable<string> GetValues(string name) =>
        Comments
            .Where(comment => string.Equals(comment.Key, name, StringComparison.OrdinalIgnoreCase))
            .Select(static comment => comment.Value);

    internal static OggOpusTags Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < MinimumLength || !packet.StartsWith("OpusTags"u8))
        {
            throw new InvalidDataException(
                "The stream has no comment header after its identification header."
            );
        }

        ReadOnlySpan<byte> rest = packet[8..];
        string vendor = ReadText(ref rest);
        uint count = ReadLength(ref rest);

        // The count is not to be trusted with an allocation: each comment takes at least its length field.
        if (count > rest.Length / 4)
        {
            throw new InvalidDataException("The comment header is cut short.");
        }

        List<KeyValuePair<string, string>> comments = new((int)count);
        for (uint i = 0; i < count; i++)
        {
            string comment = ReadText(ref rest);
            int equals = comment.IndexOf('=', StringComparison.Ordinal);

            // Files with a malformed comment are common enough; the audio does not depend on it.
            if (equals > 0 && !comment.AsSpan(0, equals).ContainsAnyExceptInRange(' ', '}'))
            {
                comments.Add(new(comment[..equals], comment[(equals + 1)..]));
            }
        }

        return new OggOpusTags(vendor, comments);
    }

    internal void WriteTo(Span<byte> packet)
    {
        "OpusTags"u8.CopyTo(packet);
        Span<byte> rest = packet[8..];
        WriteText(ref rest, Vendor);
        BinaryPrimitives.WriteUInt32LittleEndian(rest, (uint)Comments.Count);
        rest = rest[4..];
        foreach ((string name, string value) in Comments)
        {
            WriteText(ref rest, $"{name}={value}");
        }
    }

    private static uint ReadLength(ref ReadOnlySpan<byte> rest)
    {
        if (rest.Length < 4)
        {
            throw new InvalidDataException("The comment header is cut short.");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(rest);
        rest = rest[4..];
        return length;
    }

    private static string ReadText(ref ReadOnlySpan<byte> rest)
    {
        uint length = ReadLength(ref rest);
        if (length > rest.Length)
        {
            throw new InvalidDataException("The comment header is cut short.");
        }

        string text = Encoding.UTF8.GetString(rest[..(int)length]);
        rest = rest[(int)length..];
        return text;
    }

    private static void WriteText(ref Span<byte> rest, string text)
    {
        int length = Encoding.UTF8.GetBytes(text, rest[4..]);
        BinaryPrimitives.WriteUInt32LittleEndian(rest, (uint)length);
        rest = rest[(4 + length)..];
    }

    private int? Gain(string name) =>
        GetValues(name).FirstOrDefault() is { } text
        && short.TryParse(
            text,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out short gain
        )
            ? gain
            : null;
}
