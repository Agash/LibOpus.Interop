using System.Diagnostics.CodeAnalysis;

namespace LibOpus.Interop.Model;

/// <summary>The weights that come with libopus.</summary>
public static class OpusStandardModel
{
    private static readonly Lazy<OpusModel> _shared = new(Load);

    /// <summary>
    /// Gets the model, loaded on the first use and kept for the life of the process: 5 MB that every encoder and decoder
    /// shares.
    /// </summary>
    public static OpusModel Shared => _shared.Value;

    [SuppressMessage(
        "Design",
        "MA0045:Do not use blocking calls in a sync method",
        Justification = "The resource is memory; there is nothing to wait for."
    )]
    private static OpusModel Load()
    {
        // An embedded resource lies in the memory the assembly is mapped into.
        using UnmanagedMemoryStream weights = (UnmanagedMemoryStream?)
            typeof(OpusStandardModel).Assembly.GetManifestResourceStream("opus-weights.bin")
            ?? throw new InvalidOperationException("This build of the package has no weights.");
        unsafe
        {
            // SAFETY: the stream gives its memory and length, and the model copies it before the stream is disposed.
            return new OpusModel(
                new ReadOnlySpan<byte>(weights.PositionPointer, checked((int)weights.Length))
            );
        }
    }
}
