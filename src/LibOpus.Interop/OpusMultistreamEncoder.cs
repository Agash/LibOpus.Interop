#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// An Opus encoder for more than two channels (libopus <c>OpusMSEncoder</c>): several mono and stereo streams in one
/// packet, laid out by an <see cref="OpusChannelMapping"/>. Surround layouts share the bitrate among their streams by what
/// is audible, and code the low-frequency channel as such.
/// </summary>
public sealed class OpusMultistreamEncoder : OpusPcmEncoder
{
    /// <summary>Creates an encoder.</summary>
    /// <param name="sampleRate">
    /// The input's rate: 8000, 12000, 16000, 24000, 48000 or 96000 Hz. What lies above 20 kHz is coded only with
    /// <see cref="OpusPcmEncoder.QualityExtension"/>.
    /// </param>
    /// <param name="mapping">Which streams carry the channels; not a projection, which <see cref="OpusProjectionEncoder"/> codes.</param>
    /// <param name="application">What the encoder is tuned for.</param>
    /// <exception cref="OpusException">libopus refused the arguments, such as a mapping that leaves a stream without input.</exception>
    public OpusMultistreamEncoder(
        int sampleRate,
        OpusChannelMapping mapping,
        OpusApplication application
    )
        : base(Create(sampleRate, mapping, application), sampleRate, mapping.Channels) =>
        Mapping = mapping;

    /// <summary>Which streams carry the channels, as a decoder needs to know it.</summary>
    public OpusChannelMapping Mapping { get; }

    /// <inheritdoc/>
    public override int MaxPacketBytes =>
        // What libopus lets one stream of a packet take, with two bytes for its length.
        Mapping.StreamCount * ((6 * 1275) + 12 + 2);

    /// <summary>One stream's own encoder, for what libopus controls only per stream.</summary>
    /// <param name="index">The stream; the coupled ones, which are stereo, come first.</param>
    /// <returns>The encoder inside this one. Disposing it leaves this one as it is.</returns>
    public OpusEncoder GetStream(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Mapping.StreamCount);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, and where the stream's goes is a local.
            Native.OpusEncoder* stream;
            _ = OpusException.ThrowIfError(
                opus_interop_multistream_encoder_ctl_get_state(
                    (Native.OpusMSEncoder*)state.Pointer,
                    OPUS_MULTISTREAM_GET_ENCODER_STATE_REQUEST,
                    index,
                    &stream
                )
            );
            return new OpusEncoder(
                new CodecState((nint)stream, State),
                SampleRate,
                index < Mapping.CoupledStreamCount ? 2 : 1
            );
        }
    }

    /// <inheritdoc/>
    public override void UseModel(OpusModel model)
    {
        for (int stream = 0; stream < Mapping.StreamCount; stream++)
        {
            using OpusEncoder encoder = GetStream(stream);
            encoder.UseModel(model);
        }
    }

    /// <inheritdoc/>
    private protected override unsafe int EncodeFloat(
        nint state,
        float* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_multistream_encode_float((Native.OpusMSEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Encode16(
        nint state,
        short* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_multistream_encode((Native.OpusMSEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int EncodeInt24(
        nint state,
        int* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_multistream_encode24((Native.OpusMSEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Control(nint state, int request) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_multistream_encoder_ctl((Native.OpusMSEncoder*)state, request));

    /// <inheritdoc/>
    private protected override unsafe int ControlSet(nint state, int request, int value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_multistream_encoder_ctl_set((Native.OpusMSEncoder*)state, request, value));

    /// <inheritdoc/>
    private protected override unsafe int ControlGet(nint state, int request, int* value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_multistream_encoder_ctl_get((Native.OpusMSEncoder*)state, request, value));

    // libopus reads the other settings back from the first stream and has no case for this one.
    private protected override OpusBandwidth GetMaxBandwidth()
    {
        using OpusEncoder first = GetStream(0);
        return first.MaxBandwidth;
    }

    private static CodecState Create(
        int sampleRate,
        OpusChannelMapping mapping,
        OpusApplication application
    )
    {
        ArgumentNullException.ThrowIfNull(mapping);
        OpusFormat.Check(sampleRate);
        mapping.ThrowIfProjection();
        unsafe
        {
            // SAFETY: the table is pinned and has a byte for each channel, and the rest are locals.
            int error;
            Native.OpusMSEncoder* encoder;
            if (
                mapping.Family
                is OpusChannelMapping.SurroundFamily
                    or OpusChannelMapping.AmbisonicsFamily
            )
            {
                // libopus knows these families and lays them out itself, the same way.
                int streams;
                int coupled;
                byte* table = stackalloc byte[byte.MaxValue];
                encoder = opus_multistream_surround_encoder_create(
                    sampleRate,
                    mapping.Channels,
                    mapping.Family,
                    &streams,
                    &coupled,
                    table,
                    (int)application,
                    &error
                );
            }
            else
            {
                fixed (byte* table = mapping.Table.Span)
                {
                    encoder = opus_multistream_encoder_create(
                        sampleRate,
                        mapping.Channels,
                        mapping.StreamCount,
                        mapping.CoupledStreamCount,
                        table,
                        (int)application,
                        &error
                    );
                }
            }

            _ = OpusException.ThrowIfError(error);
            return new CodecState((nint)encoder, Free);
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state is an encoder made in Create, freed once by its handle.
            opus_multistream_encoder_destroy((Native.OpusMSEncoder*)state);
        }
    }
}
