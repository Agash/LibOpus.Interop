using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// An Opus decoder (libopus <c>OpusDecoder</c>) for mono or stereo: packets in, PCM out. Any packet decodes at any rate
/// and either channel count.
/// </summary>
public sealed class OpusDecoder : OpusPcmDecoder
{
    /// <summary>Creates a decoder.</summary>
    /// <param name="sampleRate">
    /// The output's rate: 8000, 12000, 16000, 24000, 48000 or 96000 Hz, whatever the encoder's was.
    /// </param>
    /// <param name="channels">1 or 2.</param>
    /// <exception cref="OpusException">libopus refused the arguments.</exception>
    public OpusDecoder(int sampleRate, int channels)
        : base(Create(sampleRate, channels), sampleRate, channels) { }

    // One stream inside a multistream decoder.
    internal OpusDecoder(CodecState state, int sampleRate, int channels)
        : base(state, sampleRate, channels) { }

    /// <summary>The pitch period of the last frame, in samples at 48 kHz; 0 for unvoiced audio.</summary>
    public int Pitch => Get(OPUS_GET_PITCH_REQUEST);

    /// <summary>
    /// Whether speech coded at 8 kHz of bandpass or less at 48 kHz output is extended to the full band. It needs an
    /// <see cref="OpusModel"/> and a <see cref="OpusPcmDecoder.Complexity"/> of 4 or more.
    /// </summary>
    public bool BandwidthExtension
    {
        get => Get(OPUS_GET_OSCE_BWE_REQUEST) != 0;
        set => Set(OPUS_SET_OSCE_BWE_REQUEST, value ? 1 : 0);
    }

    /// <summary>Whether the extensions packets carry in their padding, such as the quality extension, are skipped.</summary>
    public bool ExtensionsIgnored
    {
        get => Get(OPUS_GET_IGNORE_EXTENSIONS_REQUEST) != 0;
        set => Set(OPUS_SET_IGNORE_EXTENSIONS_REQUEST, value ? 1 : 0);
    }

    /// <summary>Decodes a lost packet's audio from the redundancy of a later one, into float samples.</summary>
    /// <param name="redundancy">What <see cref="OpusDeepRedundancyDecoder"/> read from the later packet.</param>
    /// <param name="offset">
    /// Where to start, in samples per channel at this decoder's rate before the later packet's own audio, at most
    /// <see cref="OpusDeepRedundancy.AvailableSamples"/>.
    /// </param>
    /// <param name="pcm">The duration to decode, a multiple of 2.5 ms.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The redundancy holds nothing, or the duration is not one Opus codes.</exception>
    public int DecodeDeepRedundancy(OpusDeepRedundancy redundancy, int offset, Span<float> pcm)
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        redundancy.ThrowIfNotReady();
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        using CodecState.Lease source = redundancy.State.Use();
        unsafe
        {
            // SAFETY: the leases keep both states alive, the span is pinned, and the length is its own.
            fixed (float* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    opus_decoder_dred_decode_float(
                        (Native.OpusDecoder*)state.Pointer,
                        (Native.OpusDRED*)source.Pointer,
                        offset,
                        samples,
                        frameSize
                    )
                );
            }
        }
    }

    /// <summary>Decodes a lost packet's audio from the redundancy of a later one, into 16-bit samples.</summary>
    /// <param name="redundancy">What <see cref="OpusDeepRedundancyDecoder"/> read from the later packet.</param>
    /// <param name="offset">
    /// Where to start, in samples per channel at this decoder's rate before the later packet's own audio, at most
    /// <see cref="OpusDeepRedundancy.AvailableSamples"/>.
    /// </param>
    /// <param name="pcm">The duration to decode, a multiple of 2.5 ms.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The redundancy holds nothing, or the duration is not one Opus codes.</exception>
    public int DecodeDeepRedundancy(OpusDeepRedundancy redundancy, int offset, Span<short> pcm)
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        redundancy.ThrowIfNotReady();
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        using CodecState.Lease source = redundancy.State.Use();
        unsafe
        {
            // SAFETY: the leases keep both states alive, the span is pinned, and the length is its own.
            fixed (short* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    opus_decoder_dred_decode(
                        (Native.OpusDecoder*)state.Pointer,
                        (Native.OpusDRED*)source.Pointer,
                        offset,
                        samples,
                        frameSize
                    )
                );
            }
        }
    }

    /// <summary>Decodes a lost packet's audio from the redundancy of a later one, into 24-bit samples held in 32-bit integers.</summary>
    /// <param name="redundancy">What <see cref="OpusDeepRedundancyDecoder"/> read from the later packet.</param>
    /// <param name="offset">
    /// Where to start, in samples per channel at this decoder's rate before the later packet's own audio, at most
    /// <see cref="OpusDeepRedundancy.AvailableSamples"/>.
    /// </param>
    /// <param name="pcm">The duration to decode, a multiple of 2.5 ms.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The redundancy holds nothing, or the duration is not one Opus codes.</exception>
    public int DecodeDeepRedundancy24(OpusDeepRedundancy redundancy, int offset, Span<int> pcm)
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        redundancy.ThrowIfNotReady();
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        using CodecState.Lease source = redundancy.State.Use();
        unsafe
        {
            // SAFETY: the leases keep both states alive, the span is pinned, and the length is its own.
            fixed (int* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    opus_decoder_dred_decode24(
                        (Native.OpusDecoder*)state.Pointer,
                        (Native.OpusDRED*)source.Pointer,
                        offset,
                        samples,
                        frameSize
                    )
                );
            }
        }
    }

    /// <summary>The samples per channel a packet decodes to at this decoder's rate.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>The samples.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public int GetSampleCount(ReadOnlySpan<byte> packet) =>
        OpusPacket.GetSampleCount(packet, SampleRate);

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
                opus_interop_decoder_ctl_set_blob(
                    (Native.OpusDecoder*)state.Pointer,
                    OPUS_SET_DNN_BLOB_REQUEST,
                    model.Weights.Pointer,
                    model.Weights.Length
                )
            );
        }
    }

    /// <inheritdoc/>
    private protected override unsafe int DecodeFloat(
        nint state,
        byte* packet,
        int packetLength,
        float* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_decode_float((Native.OpusDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int Decode16(
        nint state,
        byte* packet,
        int packetLength,
        short* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_decode((Native.OpusDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int DecodeInt24(
        nint state,
        byte* packet,
        int packetLength,
        int* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_decode24((Native.OpusDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int Control(nint state, int request) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_decoder_ctl((Native.OpusDecoder*)state, request));

    /// <inheritdoc/>
    private protected override unsafe int ControlSet(nint state, int request, int value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_decoder_ctl_set((Native.OpusDecoder*)state, request, value));

    /// <inheritdoc/>
    private protected override unsafe int ControlGet(nint state, int request, int* value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_decoder_ctl_get((Native.OpusDecoder*)state, request, value));

    private static CodecState Create(int sampleRate, int channels)
    {
        OpusFormat.Check(sampleRate, channels);
        unsafe
        {
            // SAFETY: the error is a local; libopus checks the numbers.
            int error;
            Native.OpusDecoder* decoder = opus_decoder_create(sampleRate, channels, &error);
            _ = OpusException.ThrowIfError(error);
            return new CodecState((nint)decoder, Free);
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state is a decoder made in Create, freed once by its handle.
            opus_decoder_destroy((Native.OpusDecoder*)state);
        }
    }
}
