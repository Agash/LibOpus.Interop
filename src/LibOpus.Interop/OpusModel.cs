using System.Buffers.Binary;

namespace LibOpus.Interop;

/// <summary>
/// The weights of libopus's neural features: deep redundancy, concealment of losses, enhancement of speech coded at low
/// rates, and bandwidth extension. libopus has the code of these features; the weights are 5 MB, so they come separately,
/// in the <c>LibOpus.Interop.Model</c> package or from a file. One model serves any number of encoders and decoders.
/// </summary>
/// <remarks>The weights belong to a libopus version: use the package of the same version as this one.</remarks>
public sealed class OpusModel
{
    // A record's header, libopus's WeightHead: "DNNw", then the version, the type, the size, the size with padding and
    // the name, zero-terminated.
    private const int HeaderLength = 64;

    /// <summary>Loads a model.</summary>
    /// <param name="weights">The weights, in the format <c>OPUS_SET_DNN_BLOB</c> takes; they are copied.</param>
    /// <exception cref="InvalidDataException">The data is not a model.</exception>
    public OpusModel(ReadOnlySpan<byte> weights)
    {
        // libopus reads a file it cannot parse through a null pointer, so it only ever gets one that parses.
        Validate(weights);
        Weights = new ModelWeights(weights.Length);
        unsafe
        {
            // SAFETY: the memory was allocated with this length.
            weights.CopyTo(new Span<byte>(Weights.Pointer, Weights.Length));
        }
    }

    internal ModelWeights Weights { get; }

    /// <summary>Loads a model from a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The model.</returns>
    /// <exception cref="InvalidDataException">The file is not a model.</exception>
    public static async Task<OpusModel> LoadAsync(
        string path,
        CancellationToken cancellationToken = default
    ) => new(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));

    // What the loading controls return: 0, or anything else when an array is missing or has another size.
    internal static void ThrowIfRefused(int result)
    {
        if (result != 0)
        {
            throw new OpusException(
                $"The model does not fit {OpusLibrary.Version}: it lacks an array or has one of another size."
            );
        }
    }

    private static void Validate(ReadOnlySpan<byte> weights)
    {
        if (weights.IsEmpty)
        {
            throw new InvalidDataException("The model is empty.");
        }

        while (!weights.IsEmpty)
        {
            if (weights.Length < HeaderLength || !weights.StartsWith("DNNw"u8))
            {
                throw new InvalidDataException("The data is not an Opus model.");
            }

            int size = BinaryPrimitives.ReadInt32LittleEndian(weights[12..]);
            int padded = BinaryPrimitives.ReadInt32LittleEndian(weights[16..]);
            if (
                size <= 0
                || padded < size
                || padded > weights.Length - HeaderLength
                || weights[HeaderLength - 1] != 0
            )
            {
                throw new InvalidDataException("The model is damaged or cut short.");
            }

            weights = weights[(HeaderLength + padded)..];
        }
    }
}
