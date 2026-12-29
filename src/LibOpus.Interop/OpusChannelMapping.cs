namespace LibOpus.Interop;

/// <summary>
/// How the channels of a signal are carried by Opus streams, each mono or stereo (RFC 7845 section 5.1.1 and RFC 8486):
/// what the multistream types are created with, and what an Ogg Opus header records.
/// </summary>
public sealed class OpusChannelMapping
{
    /// <summary>The family of a single mono or stereo stream.</summary>
    public const byte SingleStreamFamily = 0;

    /// <summary>The family of 1 to 8 channels in the Vorbis order: surround sound up to 7.1.</summary>
    public const byte SurroundFamily = 1;

    /// <summary>The family of ambisonics with each channel in a stream of its own.</summary>
    public const byte AmbisonicsFamily = 2;

    /// <summary>The family of ambisonics mixed into stereo streams, with a matrix that unmixes them.</summary>
    public const byte ProjectionFamily = 3;

    /// <summary>The family of channels without a defined meaning.</summary>
    public const byte DiscreteFamily = 255;

    /// <summary>The table entry of a channel that is silent.</summary>
    public const byte Silence = 255;

    private OpusChannelMapping(
        byte family,
        int channels,
        int streams,
        int coupledStreams,
        ReadOnlyMemory<byte> table,
        ReadOnlyMemory<byte> matrix
    )
    {
        Family = family;
        Channels = channels;
        StreamCount = streams;
        CoupledStreamCount = coupledStreams;
        Table = table;
        DemixingMatrix = matrix;
    }

    /// <summary>One mono stream.</summary>
    public static OpusChannelMapping Mono { get; } =
        new(SingleStreamFamily, 1, 1, 0, new byte[] { 0 }, default);

    /// <summary>One stereo stream.</summary>
    public static OpusChannelMapping Stereo { get; } =
        new(SingleStreamFamily, 2, 1, 1, new byte[] { 0, 1 }, default);

    /// <summary>What the channels mean (the Opus Channel Mapping Families registry).</summary>
    public byte Family { get; }

    /// <summary>The channels.</summary>
    public int Channels { get; }

    /// <summary>The streams in each packet.</summary>
    public int StreamCount { get; }

    /// <summary>How many of the streams, the first ones, are stereo.</summary>
    public int CoupledStreamCount { get; }

    /// <summary>
    /// For each channel, the decoded channel it takes: twice the stream for a coupled stream's left and one more for its
    /// right, then one for each mono stream, or <see cref="Silence"/>. Empty for a projection.
    /// </summary>
    public ReadOnlyMemory<byte> Table { get; }

    /// <summary>
    /// The matrix that unmixes a projection, in the form RFC 8486 section 3.2 stores it: 16-bit little-endian Q15
    /// coefficients, one column for each decoded channel. Empty for every other family.
    /// </summary>
    public ReadOnlyMemory<byte> DemixingMatrix { get; }

    /// <summary>
    /// Surround sound in the Vorbis channel order. 1 and 2 are mono and stereo, 3 left, center, right, 4 quadraphonic, 5
    /// left, center, right and the two rears, 6 the same with the low-frequency channel last (5.1), 7 is 6.1 and 8 is 7.1.
    /// </summary>
    /// <param name="channels">1 to 8.</param>
    /// <returns>The mapping.</returns>
    public static OpusChannelMapping Surround(int channels) =>
        channels switch
        {
            // RFC 7845 section 5.1.1.2 defines the order, and libopus which channels share a stream.
            1 => new(SurroundFamily, 1, 1, 0, new byte[] { 0 }, default),
            2 => new(SurroundFamily, 2, 1, 1, new byte[] { 0, 1 }, default),
            3 => new(SurroundFamily, 3, 2, 1, new byte[] { 0, 2, 1 }, default),
            4 => new(SurroundFamily, 4, 2, 2, new byte[] { 0, 1, 2, 3 }, default),
            5 => new(SurroundFamily, 5, 3, 2, new byte[] { 0, 4, 1, 2, 3 }, default),
            6 => new(SurroundFamily, 6, 4, 2, new byte[] { 0, 4, 1, 2, 3, 5 }, default),
            7 => new(SurroundFamily, 7, 4, 3, new byte[] { 0, 4, 1, 2, 3, 5, 6 }, default),
            8 => new(SurroundFamily, 8, 5, 3, new byte[] { 0, 6, 1, 2, 3, 4, 5, 7 }, default),
            _ => throw new ArgumentOutOfRangeException(
                nameof(channels),
                channels,
                "Surround layouts have 1 to 8 channels."
            ),
        };

    /// <summary>
    /// Ambisonics in ACN order and SN3D normalization with each channel in a mono stream (RFC 8486 section 3.1).
    /// </summary>
    /// <param name="channels">
    /// (order + 1)² for an order of 0 to 14, with 2 more for a stereo track that does not turn with the listener's head.
    /// </param>
    /// <returns>The mapping.</returns>
    public static OpusChannelMapping Ambisonics(int channels)
    {
        int side = (int)Math.Sqrt(Math.Clamp(channels, 0, 227));
        int spherical = side * side;
        if (side == 0 || channels - spherical is not (0 or 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(channels),
                channels,
                "Ambisonics have a square number of channels up to 225, and 2 more with a stereo track."
            );
        }

        int coupled = channels == spherical ? 0 : 1;
        byte[] table = new byte[channels];
        for (int i = 0; i < channels; i++)
        {
            // The stereo track is the last two channels and, as every coupled stream, the first stream.
            table[i] = (byte)(i < spherical ? i + (2 * coupled) : i - spherical);
        }

        return new(AmbisonicsFamily, channels, spherical + coupled, coupled, table, default);
    }

    /// <summary>Channels without a defined meaning, each in a mono stream.</summary>
    /// <param name="channels">1 to 255.</param>
    /// <returns>The mapping.</returns>
    public static OpusChannelMapping Discrete(int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, byte.MaxValue);
        byte[] table = new byte[channels];
        for (int i = 0; i < channels; i++)
        {
            table[i] = (byte)i;
        }

        return new(DiscreteFamily, channels, channels, 0, table, default);
    }

    /// <summary>A mapping of your own, or one read from a header.</summary>
    /// <param name="family">What the channels mean.</param>
    /// <param name="streams">The streams.</param>
    /// <param name="coupledStreams">How many of them, the first ones, are stereo.</param>
    /// <param name="table">For each channel, the decoded channel it takes, as <see cref="Table"/> describes.</param>
    /// <returns>The mapping.</returns>
    /// <exception cref="ArgumentException">The table names a decoded channel the streams do not have.</exception>
    public static OpusChannelMapping Create(
        byte family,
        int streams,
        int coupledStreams,
        ReadOnlySpan<byte> table
    )
    {
        CheckStreams(streams, coupledStreams);
        if (family == ProjectionFamily)
        {
            throw new ArgumentException(
                "A projection has a matrix in place of a table.",
                nameof(family)
            );
        }

        if (table.IsEmpty || table.Length > byte.MaxValue)
        {
            throw new ArgumentException(
                "The table has an entry for each of 1 to 255 channels.",
                nameof(table)
            );
        }

        foreach (byte entry in table)
        {
            if (entry >= streams + coupledStreams && entry != Silence)
            {
                throw new ArgumentException(
                    "The table names a decoded channel the streams do not have.",
                    nameof(table)
                );
            }
        }

        return new(family, table.Length, streams, coupledStreams, table.ToArray(), default);
    }

    /// <summary>Ambisonics mixed into streams, with the matrix that unmixes them (RFC 8486 section 3.2).</summary>
    /// <param name="channels">The channels the matrix gives.</param>
    /// <param name="streams">The streams.</param>
    /// <param name="coupledStreams">How many of them, the first ones, are stereo.</param>
    /// <param name="demixingMatrix">The matrix, as <see cref="DemixingMatrix"/> describes.</param>
    /// <returns>The mapping.</returns>
    /// <exception cref="ArgumentException">The matrix does not have the size the channels and streams give it.</exception>
    public static OpusChannelMapping Projection(
        int channels,
        int streams,
        int coupledStreams,
        ReadOnlySpan<byte> demixingMatrix
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, byte.MaxValue);
        CheckStreams(streams, coupledStreams);
        return demixingMatrix.Length == 2 * channels * (streams + coupledStreams)
            ? new(
                ProjectionFamily,
                channels,
                streams,
                coupledStreams,
                default,
                demixingMatrix.ToArray()
            )
            : throw new ArgumentException(
                "The matrix has a 16-bit coefficient for each channel and decoded channel.",
                nameof(demixingMatrix)
            );
    }

    internal void ThrowIfProjection()
    {
        if (Family == ProjectionFamily)
        {
            throw new ArgumentException(
                "A projection needs the projection encoder and decoder.",
                "mapping"
            );
        }
    }

    private static void CheckStreams(int streams, int coupledStreams)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(streams, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(coupledStreams);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(coupledStreams, streams);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(streams, byte.MaxValue - coupledStreams);
    }
}
