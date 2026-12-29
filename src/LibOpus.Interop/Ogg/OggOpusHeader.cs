using System.Buffers.Binary;

namespace LibOpus.Interop.Ogg;

/// <summary>
/// The identification header of an Ogg Opus stream (RFC 7845 section 5.1): what a decoder has to know before the first
/// packet.
/// </summary>
public sealed class OggOpusHeader
{
    private const int FixedLength = 19;

    /// <summary>Creates a header.</summary>
    /// <param name="mapping">The channels and streams.</param>
    /// <param name="preSkip">
    /// The samples per channel at 48 kHz a decoder drops from the start: at least the encoder's
    /// <see cref="OpusPcmEncoder.Lookahead"/> at that rate (RFC 7845 section 4.2).
    /// </param>
    /// <param name="inputSampleRate">The rate the audio had before encoding, for information; 0 when unknown.</param>
    /// <param name="outputGain">The gain a decoder applies, in Q8 dB units (256 is 1 dB).</param>
    public OggOpusHeader(
        OpusChannelMapping mapping,
        int preSkip,
        int inputSampleRate = 0,
        int outputGain = 0
    )
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentOutOfRangeException.ThrowIfNegative(preSkip);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(preSkip, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfNegative(inputSampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputGain, short.MinValue);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(outputGain, short.MaxValue);
        Mapping = mapping;
        PreSkip = preSkip;
        InputSampleRate = inputSampleRate;
        OutputGain = outputGain;
    }

    /// <summary>The channels and streams.</summary>
    public OpusChannelMapping Mapping { get; }

    /// <summary>The samples per channel at 48 kHz a decoder drops from the start.</summary>
    public int PreSkip { get; }

    /// <summary>The rate the audio had before encoding; 0 when unknown.</summary>
    public int InputSampleRate { get; }

    /// <summary>The gain a decoder applies, in Q8 dB units.</summary>
    public int OutputGain { get; }

    internal int Length =>
        Mapping.Family == OpusChannelMapping.SingleStreamFamily
            ? FixedLength
            : FixedLength + 2 + Mapping.Table.Length + Mapping.DemixingMatrix.Length;

    /// <summary>The header for what an encoder makes: its channels, lookahead and, for a projection, gain.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <param name="inputSampleRate">The rate the audio had before encoding; the encoder's when null.</param>
    /// <returns>The header.</returns>
    public static OggOpusHeader For(OpusPcmEncoder encoder, int? inputSampleRate = null)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        (OpusChannelMapping mapping, int gain) = encoder switch
        {
            OpusEncoder { Channels: 1 } => (OpusChannelMapping.Mono, 0),
            OpusEncoder => (OpusChannelMapping.Stereo, 0),
            OpusMultistreamEncoder multistream => (multistream.Mapping, 0),
            OpusProjectionEncoder projection => (projection.Mapping, projection.DemixingGain),
        };
        int preSkip = (int)(encoder.Lookahead * (long)OggOpus.SampleRate / encoder.SampleRate);
        return new OggOpusHeader(mapping, preSkip, inputSampleRate ?? encoder.SampleRate, gain);
    }

    /// <summary>A decoder for the stream, with the header's gain set.</summary>
    /// <param name="sampleRate">The rate to decode at.</param>
    /// <returns>The decoder.</returns>
    /// <exception cref="OpusException">libopus refused the layout.</exception>
    public OpusPcmDecoder CreateDecoder(int sampleRate = OggOpus.SampleRate)
    {
        OpusPcmDecoder decoder = Mapping.Family switch
        {
            OpusChannelMapping.SingleStreamFamily => new OpusDecoder(sampleRate, Mapping.Channels),
            OpusChannelMapping.ProjectionFamily => new OpusProjectionDecoder(sampleRate, Mapping),
            _ => new OpusMultistreamDecoder(sampleRate, Mapping),
        };
        decoder.Gain = OutputGain;
        return decoder;
    }

    internal static bool IsHeader(ReadOnlySpan<byte> packet) => packet.StartsWith("OpusHead"u8);

    internal static OggOpusHeader Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < FixedLength || !IsHeader(packet))
        {
            throw new InvalidDataException("The identification header is cut short.");
        }

        // Section 5.1: a version with the same upper four bits is compatible.
        if ((packet[8] & 0xF0) != 0)
        {
            throw new InvalidDataException(
                "The stream has a version of Ogg Opus this library does not know."
            );
        }

        int preSkip = BinaryPrimitives.ReadUInt16LittleEndian(packet[10..]);
        uint inputSampleRate = BinaryPrimitives.ReadUInt32LittleEndian(packet[12..]);
        int gain = BinaryPrimitives.ReadInt16LittleEndian(packet[16..]);
        OpusChannelMapping mapping = ParseMapping(packet[9], packet[18], packet[FixedLength..]);
        return new OggOpusHeader(
            mapping,
            preSkip,
            inputSampleRate > int.MaxValue ? 0 : (int)inputSampleRate,
            gain
        );
    }

    internal void WriteTo(Span<byte> packet)
    {
        "OpusHead"u8.CopyTo(packet);
        packet[8] = 1;
        packet[9] = (byte)Mapping.Channels;
        BinaryPrimitives.WriteUInt16LittleEndian(packet[10..], (ushort)PreSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[12..], (uint)InputSampleRate);
        BinaryPrimitives.WriteInt16LittleEndian(packet[16..], (short)OutputGain);
        packet[18] = Mapping.Family;
        if (Mapping.Family == OpusChannelMapping.SingleStreamFamily)
        {
            return;
        }

        packet[19] = (byte)Mapping.StreamCount;
        packet[20] = (byte)Mapping.CoupledStreamCount;

        // Family 3 has its matrix in place of the table (RFC 8486 section 3.2); one of the two is empty.
        Mapping.Table.Span.CopyTo(packet[21..]);
        Mapping.DemixingMatrix.Span.CopyTo(packet[21..]);
    }

    private static OpusChannelMapping ParseMapping(
        int channels,
        byte family,
        ReadOnlySpan<byte> table
    )
    {
        if (family == OpusChannelMapping.SingleStreamFamily)
        {
            return channels switch
            {
                1 => OpusChannelMapping.Mono,
                2 => OpusChannelMapping.Stereo,
                _ => throw new InvalidDataException("A single stream has one or two channels."),
            };
        }

        if (channels == 0 || table.Length < 2)
        {
            throw new InvalidDataException("The identification header has no channel mapping.");
        }

        int streams = table[0];
        int coupled = table[1];
        int length =
            family == OpusChannelMapping.ProjectionFamily
                ? 2 * channels * (streams + coupled)
                : channels;
        if (table.Length - 2 < length)
        {
            throw new InvalidDataException("The channel mapping is cut short.");
        }

        table = table.Slice(2, length);
        try
        {
            return family == OpusChannelMapping.ProjectionFamily
                ? OpusChannelMapping.Projection(channels, streams, coupled, table)
                : OpusChannelMapping.Create(family, streams, coupled, table);
        }
        catch (ArgumentException invalid)
        {
            throw new InvalidDataException("The channel mapping contradicts itself.", invalid);
        }
    }
}
