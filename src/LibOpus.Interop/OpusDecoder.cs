#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Globalization;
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

    /// <summary>
    /// Fills a gap with float samples, from the deep redundancy of the packet after it and, for what lies further back
    /// than that reaches, with <see cref="OpusPcmDecoder.ConcealLoss(Span{float})"/>.
    /// </summary>
    /// <param name="redundancy">What read the packet after the gap, which is itself decoded by the next call.</param>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    /// <returns>The samples per channel that came from the redundancy, at the end of the gap.</returns>
    /// <exception cref="ArgumentException">
    /// The redundancy is read at another rate, or the gap is no multiple of 2.5 ms.
    /// </exception>
    public int DecodeDeepRedundancy(OpusDeepRedundancyDecoder redundancy, Span<float> pcm)
    {
        int concealed = ConcealedSamples(redundancy, pcm.Length) * Channels;
        ConcealLoss(pcm[..concealed]);
        return DecodeRedundancy(redundancy, pcm[concealed..]);
    }

    /// <summary>
    /// Fills a gap with 16-bit samples, from the deep redundancy of the packet after it and, for what lies further back
    /// than that reaches, with <see cref="OpusPcmDecoder.ConcealLoss(Span{short})"/>.
    /// </summary>
    /// <param name="redundancy">What read the packet after the gap, which is itself decoded by the next call.</param>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    /// <returns>The samples per channel that came from the redundancy, at the end of the gap.</returns>
    /// <exception cref="ArgumentException">
    /// The redundancy is read at another rate, or the gap is no multiple of 2.5 ms.
    /// </exception>
    public int DecodeDeepRedundancy(OpusDeepRedundancyDecoder redundancy, Span<short> pcm)
    {
        int concealed = ConcealedSamples(redundancy, pcm.Length) * Channels;
        ConcealLoss(pcm[..concealed]);
        return DecodeRedundancy(redundancy, pcm[concealed..]);
    }

    /// <summary>
    /// Fills a gap with 24-bit samples held in 32-bit integers, from the deep redundancy of the packet after it and, for what lies further back
    /// than that reaches, with <see cref="OpusPcmDecoder.ConcealLoss24(Span{int})"/>.
    /// </summary>
    /// <param name="redundancy">What read the packet after the gap, which is itself decoded by the next call.</param>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    /// <returns>The samples per channel that came from the redundancy, at the end of the gap.</returns>
    /// <exception cref="ArgumentException">
    /// The redundancy is read at another rate, or the gap is no multiple of 2.5 ms.
    /// </exception>
    public int DecodeDeepRedundancy24(OpusDeepRedundancyDecoder redundancy, Span<int> pcm)
    {
        int concealed = ConcealedSamples(redundancy, pcm.Length) * Channels;
        ConcealLoss24(pcm[..concealed]);
        return DecodeRedundancy(redundancy, pcm[concealed..]);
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

    // How much of a gap lies further back than the redundancy reaches, in whole steps of 2.5 ms.
    private int ConcealedSamples(OpusDeepRedundancyDecoder redundancy, int samples)
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        ThrowIfNotLossDuration(samples);
        if (redundancy.SampleRate != SampleRate)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The redundancy is read at {redundancy.SampleRate} Hz and this decoder runs at {SampleRate} Hz."
                ),
                nameof(redundancy)
            );
        }

        int step = SampleRate / 400;
        int gap = FrameSize(samples);
        return gap - Math.Min(gap, redundancy.AvailableSamples / step * step);
    }

    private int DecodeRedundancy<T>(OpusDeepRedundancyDecoder redundancy, Span<T> pcm)
        where T : unmanaged
    {
        int samples = FrameSize(pcm.Length);
        if (samples == 0)
        {
            return 0;
        }

        using CodecState.Lease state = State.Use();
        using CodecState.Lease source = redundancy.Process();
        for (int left = samples; left > 0; )
        {
            // 20 ms at a time, the usual packet, each placed by its distance from the packet after the gap.
            int frameSize = Math.Min(left, SampleRate / 50);
            unsafe
            {
                // SAFETY: the leases keep both states alive, and the span is pinned and holds what is left.
                fixed (T* target = pcm[((samples - left) * Channels)..])
                {
                    _ = OpusException.ThrowIfError(
                        DecodeRedundancy(
                            (Native.OpusDecoder*)state.Pointer,
                            (Native.OpusDRED*)source.Pointer,
                            left,
                            target,
                            frameSize
                        )
                    );
                }
            }

            left -= frameSize;
        }

        return samples;
    }

    /// <summary>Calls libopus's function for the kind of sample.</summary>
    /// <safety>The states are alive, and the target holds the frame.</safety>
    private static unsafe int DecodeRedundancy<T>(
        Native.OpusDecoder* state,
        Native.OpusDRED* source,
        int offset,
        T* target,
        int frameSize
    )
        where T : unmanaged
    {
        // SAFETY: the caller's contract is that of libopus, and the pointer is cast to its own type.
        unsafe
        {
            if (typeof(T) == typeof(float))
            {
                return opus_decoder_dred_decode_float(
                    state,
                    source,
                    offset,
                    (float*)target,
                    frameSize
                );
            }

            return typeof(T) == typeof(short)
                ? opus_decoder_dred_decode(state, source, offset, (short*)target, frameSize)
                : opus_decoder_dred_decode24(state, source, offset, (int*)target, frameSize);
        }
    }
}
