#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// An Opus encoder for ambisonics (libopus <c>OpusProjectionEncoder</c>, RFC 8486's channel mapping family 3): the
/// channels are mixed into stereo streams before coding, which predicts better between them than coding each alone, and a
/// decoder unmixes them with the matrix in <see cref="Mapping"/>.
/// </summary>
public sealed class OpusProjectionEncoder : OpusPcmEncoder
{
    /// <summary>Creates an encoder.</summary>
    /// <param name="sampleRate">
    /// The input's rate: 8000, 12000, 16000, 24000, 48000 or 96000 Hz. What lies above 20 kHz is coded only with
    /// <see cref="OpusPcmEncoder.QualityExtension"/>.
    /// </param>
    /// <param name="channels">
    /// (order + 1)² for ambisonics of order 1 to 5 in ACN order and SN3D normalization, with 2 more for a stereo track
    /// that does not turn with the listener's head: 4, 6, 9, 11, 16, 18, 25, 27, 36 or 38.
    /// </param>
    /// <param name="application">What the encoder is tuned for.</param>
    /// <exception cref="OpusException">libopus refused the arguments.</exception>
    public OpusProjectionEncoder(int sampleRate, int channels, OpusApplication application)
        : base(Create(sampleRate, channels, application), sampleRate, channels)
    {
        byte[] matrix = new byte[Get(OPUS_PROJECTION_GET_DEMIXING_MATRIX_SIZE_REQUEST)];
        using (CodecState.Lease state = State.Use())
        {
            unsafe
            {
                // SAFETY: the lease keeps the state alive, and the array is pinned and has the size libopus named.
                fixed (byte* data = matrix)
                {
                    _ = OpusException.ThrowIfError(
                        opus_interop_projection_encoder_ctl_get_matrix(
                            (Native.OpusProjectionEncoder*)state.Pointer,
                            OPUS_PROJECTION_GET_DEMIXING_MATRIX_REQUEST,
                            data,
                            matrix.Length
                        )
                    );
                }
            }
        }

        DemixingGain = Get(OPUS_PROJECTION_GET_DEMIXING_MATRIX_GAIN_REQUEST);
        Mapping = OpusChannelMapping.Projection(channels, (channels + 1) / 2, channels / 2, matrix);
    }

    /// <summary>The streams and the matrix a decoder unmixes them with.</summary>
    public OpusChannelMapping Mapping { get; }

    /// <summary>
    /// The gain a decoder applies after the matrix, in Q8 dB units: its <see cref="OpusPcmDecoder.Gain"/>, or the output
    /// gain of an Ogg stream's header.
    /// </summary>
    public int DemixingGain { get; }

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
                opus_interop_projection_encoder_ctl_get_state(
                    (Native.OpusProjectionEncoder*)state.Pointer,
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
        unsafe(opus_projection_encode_float((Native.OpusProjectionEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Encode16(
        nint state,
        short* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_projection_encode((Native.OpusProjectionEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int EncodeInt24(
        nint state,
        int* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_projection_encode24((Native.OpusProjectionEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Control(nint state, int request) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_encoder_ctl((Native.OpusProjectionEncoder*)state, request));

    /// <inheritdoc/>
    private protected override unsafe int ControlSet(nint state, int request, int value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_encoder_ctl_set((Native.OpusProjectionEncoder*)state, request, value));

    /// <inheritdoc/>
    private protected override unsafe int ControlGet(nint state, int request, int* value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_encoder_ctl_get((Native.OpusProjectionEncoder*)state, request, value));

    // libopus reads the other settings back from the first stream and has no case for this one.
    private protected override OpusBandwidth GetMaxBandwidth()
    {
        using OpusEncoder first = GetStream(0);
        return first.MaxBandwidth;
    }

    private static CodecState Create(int sampleRate, int channels, OpusApplication application)
    {
        OpusFormat.Check(sampleRate);
        if (channels is not (4 or 6 or 9 or 11 or 16 or 18 or 25 or 27 or 36 or 38))
        {
            throw new ArgumentOutOfRangeException(
                nameof(channels),
                channels,
                "Ambisonics of order 1 to 5 have 4, 9, 16, 25 or 36 channels, and 2 more with a stereo track."
            );
        }

        unsafe
        {
            // SAFETY: the pointers are to locals; libopus checks the numbers.
            int error;
            int streams;
            int coupled;
            Native.OpusProjectionEncoder* encoder = opus_projection_ambisonics_encoder_create(
                sampleRate,
                channels,
                OpusChannelMapping.ProjectionFamily,
                &streams,
                &coupled,
                (int)application,
                &error
            );
            _ = OpusException.ThrowIfError(error);
            return new CodecState((nint)encoder, Free);
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state is an encoder made in Create, freed once by its handle.
            opus_projection_encoder_destroy((Native.OpusProjectionEncoder*)state);
        }
    }
}
