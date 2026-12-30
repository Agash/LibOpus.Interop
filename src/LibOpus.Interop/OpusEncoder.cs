#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// An Opus encoder (libopus <c>OpusEncoder</c>) for mono or stereo: PCM frames in, Opus packets out.
/// </summary>
public sealed class OpusEncoder : OpusPcmEncoder
{
    /// <summary>Creates an encoder.</summary>
    /// <param name="sampleRate">
    /// The input's rate: 8000, 12000, 16000, 24000, 48000 or 96000 Hz. What lies above 20 kHz is coded only with
    /// <see cref="OpusPcmEncoder.QualityExtension"/>.
    /// </param>
    /// <param name="channels">1 or 2.</param>
    /// <param name="application">What the encoder is tuned for.</param>
    /// <exception cref="OpusException">libopus refused the arguments.</exception>
    public OpusEncoder(int sampleRate, int channels, OpusApplication application)
        : base(Create(sampleRate, channels, application), sampleRate, channels) { }

    // One stream inside a multistream encoder.
    internal OpusEncoder(CodecState state, int sampleRate, int channels)
        : base(state, sampleRate, channels) { }

    /// <inheritdoc/>
    public override int MaxPacketBytes =>
        // Up to six frames, each capped by the encoder: at 1276 bytes, or 3825 with the quality extension.
        6 * (QualityExtension ? 3825 : 1276);

    /// <summary>Whether the last frame was coded as silence under discontinuous transmission.</summary>
    public bool InDiscontinuousTransmission => Get(OPUS_GET_IN_DTX_REQUEST) != 0;

    /// <summary>
    /// How much earlier audio each packet repeats at a very low rate, up to 1.04 s in steps of 10 ms: libopus's deep
    /// redundancy (DRED), from which <see cref="OpusDeepRedundancyDecoder"/> recovers whole bursts of lost packets. Zero,
    /// the default, for none. It needs an <see cref="OpusModel"/> and takes its share of the bitrate from
    /// <see cref="OpusPcmEncoder.PacketLossPercentage"/>.
    /// </summary>
    public TimeSpan DeepRedundancy
    {
        get => TimeSpan.FromMilliseconds(10 * Get(OPUS_GET_DRED_DURATION_REQUEST));
        set =>
            Set(
                OPUS_SET_DRED_DURATION_REQUEST,
                (int)(value.Ticks / (10 * TimeSpan.TicksPerMillisecond))
            );
    }

    /// <inheritdoc/>
    public override void UseModel(OpusModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        State.Keep(model.Weights);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, and the state keeps the weights alive.
            OpusModel.ThrowIfRefused(
                opus_interop_encoder_ctl_set_blob(
                    (Native.OpusEncoder*)state.Pointer,
                    OPUS_SET_DNN_BLOB_REQUEST,
                    model.Weights.Pointer,
                    model.Weights.Length
                )
            );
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
        unsafe(opus_encode_float((Native.OpusEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Encode16(
        nint state,
        short* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_encode((Native.OpusEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int EncodeInt24(
        nint state,
        int* pcm,
        int frameSize,
        byte* packet,
        int packetLength
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_encode24((Native.OpusEncoder*)state, pcm, frameSize, packet, packetLength));

    /// <inheritdoc/>
    private protected override unsafe int Control(nint state, int request) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_encoder_ctl((Native.OpusEncoder*)state, request));

    /// <inheritdoc/>
    private protected override unsafe int ControlSet(nint state, int request, int value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_encoder_ctl_set((Native.OpusEncoder*)state, request, value));

    /// <inheritdoc/>
    private protected override unsafe int ControlGet(nint state, int request, int* value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_encoder_ctl_get((Native.OpusEncoder*)state, request, value));

    private static CodecState Create(int sampleRate, int channels, OpusApplication application)
    {
        OpusFormat.Check(sampleRate, channels);
        unsafe
        {
            // SAFETY: the error is a local; libopus checks the numbers.
            int error;
            Native.OpusEncoder* encoder = opus_encoder_create(
                sampleRate,
                channels,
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
            opus_encoder_destroy((Native.OpusEncoder*)state);
        }
    }
}
