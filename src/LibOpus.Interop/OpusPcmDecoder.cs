#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using System.Globalization;
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// What every Opus decoder does: packets in, PCM out, with loss concealment for packets that never arrived and recovery
/// from the forward error correction of the next one. <see cref="OpusDecoder"/> gives mono and stereo,
/// <see cref="OpusMultistreamDecoder"/> more channels, and <see cref="OpusProjectionDecoder"/> ambisonics.
/// </summary>
/// <remarks>
/// A decoder keeps state from packet to packet and is used from one thread at a time. Decoding and the controls allocate
/// nothing. <see cref="ConcealLoss(Span{float})"/> fills in for a packet that never arrived.
/// </remarks>
public closed class OpusPcmDecoder : IDisposable
{
    private protected OpusPcmDecoder(CodecState state, int sampleRate, int channels)
    {
        State = state;
        SampleRate = sampleRate;
        Channels = channels;
    }

    /// <summary>The output's sample rate.</summary>
    public int SampleRate { get; }

    /// <summary>The output's channels.</summary>
    public int Channels { get; }

    /// <summary>The gain applied to the output, in Q8 dB units (256 is 1 dB), -32768 to 32767.</summary>
    public int Gain
    {
        get => Get(OPUS_GET_GAIN_REQUEST);
        set => Set(OPUS_SET_GAIN_REQUEST, value);
    }

    /// <summary>Whether CELT's phase inversion for stereo is undone, which helps downmixing to mono.</summary>
    public bool PhaseInversionDisabled
    {
        get => Get(OPUS_GET_PHASE_INVERSION_DISABLED_REQUEST) != 0;
        set => Set(OPUS_SET_PHASE_INVERSION_DISABLED_REQUEST, value ? 1 : 0);
    }

    /// <summary>
    /// The computational complexity, 0 to 10, which matters to a decoder with an <see cref="OpusModel"/>: from 5 on it
    /// conceals losses with it, from 6 on it enhances speech coded at low rates, and from 7 on with the better of the two
    /// methods.
    /// </summary>
    public int Complexity
    {
        get => Get(OPUS_GET_COMPLEXITY_REQUEST);
        set => Set(OPUS_SET_COMPLEXITY_REQUEST, value);
    }

    /// <summary>The bandpass of the last packet decoded.</summary>
    public OpusBandwidth Bandwidth => (OpusBandwidth)Get(OPUS_GET_BANDWIDTH_REQUEST);

    /// <summary>The samples per channel the last packet decoded to.</summary>
    public int LastPacketDuration => Get(OPUS_GET_LAST_PACKET_DURATION_REQUEST);

    /// <summary>The range coder's final state for the last packet, which matches the encoder's.</summary>
    public uint FinalRange => (uint)Get(OPUS_GET_FINAL_RANGE_REQUEST);

    private protected CodecState State { get; }

    /// <summary>Decodes a packet into float samples, interleaved.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="pcm">
    /// Where the samples go, with room for the packet's duration: <see cref="OpusPacket.MaxSamplesPerChannel"/>
    /// samples per channel hold any at 48 kHz.
    /// </param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt, or does not fit.</exception>
    public int Decode(ReadOnlySpan<byte> packet, Span<float> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: false);

    /// <summary>Decodes a packet into 16-bit samples, interleaved.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="pcm">
    /// Where the samples go, with room for the packet's duration: <see cref="OpusPacket.MaxSamplesPerChannel"/>
    /// samples per channel hold any at 48 kHz.
    /// </param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt, or does not fit.</exception>
    public int Decode(ReadOnlySpan<byte> packet, Span<short> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: false);

    /// <summary>Decodes a packet into 24-bit samples held in 32-bit integers, interleaved.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="pcm">
    /// Where the samples go, with room for the packet's duration: <see cref="OpusPacket.MaxSamplesPerChannel"/>
    /// samples per channel hold any at 48 kHz.
    /// </param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt, or does not fit.</exception>
    public int Decode24(ReadOnlySpan<byte> packet, Span<int> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: false);

    /// <summary>Fills a gap with float samples that continue the sound before it, fading out over time.</summary>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    public void ConcealLoss(Span<float> pcm)
    {
        ThrowIfNotLossDuration(pcm.Length);
        while (!pcm.IsEmpty)
        {
            pcm = pcm[(Decode([], pcm, redundancy: false) * Channels)..];
        }
    }

    /// <summary>Fills a gap with 16-bit samples that continue the sound before it, fading out over time.</summary>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    public void ConcealLoss(Span<short> pcm)
    {
        ThrowIfNotLossDuration(pcm.Length);
        while (!pcm.IsEmpty)
        {
            pcm = pcm[(Decode([], pcm, redundancy: false) * Channels)..];
        }
    }

    /// <summary>
    /// Fills a gap with 24-bit samples held in 32-bit integers that continue the sound before it, fading out over time.
    /// </summary>
    /// <param name="pcm">The gap, interleaved: a multiple of 2.5 ms, as long as the packets that were lost.</param>
    public void ConcealLoss24(Span<int> pcm)
    {
        ThrowIfNotLossDuration(pcm.Length);
        while (!pcm.IsEmpty)
        {
            pcm = pcm[(Decode([], pcm, redundancy: false) * Channels)..];
        }
    }

    /// <summary>
    /// Recovers the packet before <paramref name="packet"/>, which was lost, from the in-band forward error
    /// correction <paramref name="packet"/> carries, into float samples. Without any, the loss is concealed.
    /// <paramref name="packet"/> itself is decoded by the next call.
    /// </summary>
    /// <param name="packet">The packet after the lost one.</param>
    /// <param name="pcm">Exactly the lost packet's duration.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public int DecodeForwardErrorCorrection(ReadOnlySpan<byte> packet, Span<float> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: true);

    /// <summary>
    /// Recovers the packet before <paramref name="packet"/>, which was lost, from the in-band forward error
    /// correction <paramref name="packet"/> carries, into 16-bit samples. Without any, the loss is concealed.
    /// <paramref name="packet"/> itself is decoded by the next call.
    /// </summary>
    /// <param name="packet">The packet after the lost one.</param>
    /// <param name="pcm">Exactly the lost packet's duration.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public int DecodeForwardErrorCorrection(ReadOnlySpan<byte> packet, Span<short> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: true);

    /// <summary>
    /// Recovers the packet before <paramref name="packet"/>, which was lost, from the in-band forward error
    /// correction <paramref name="packet"/> carries, into 24-bit samples held in 32-bit
    /// integers. Without any, the loss is concealed. <paramref name="packet"/> itself is decoded by the next call.
    /// </summary>
    /// <param name="packet">The packet after the lost one.</param>
    /// <param name="pcm">Exactly the lost packet's duration.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public int DecodeForwardErrorCorrection24(ReadOnlySpan<byte> packet, Span<int> pcm) =>
        Decode(NotEmpty(packet), pcm, redundancy: true);

    /// <summary>
    /// Gives the decoder the weights of libopus's neural features. What they improve depends on
    /// <see cref="Complexity"/>.
    /// </summary>
    /// <param name="model">The weights, which stay loaded as long as anything uses them.</param>
    /// <exception cref="OpusException">The model is not one of this libopus version.</exception>
    public abstract void UseModel(OpusModel model);

    /// <summary>Returns the decoder to its state when created, keeping its settings.</summary>
    public void Reset()
    {
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive.
            _ = OpusException.ThrowIfError(Control(state.Pointer, OPUS_RESET_STATE));
        }
    }

    /// <inheritdoc/>
    public void Dispose() => State.Dispose();

    /// <summary>Decodes a packet into float samples.</summary>
    /// <safety>The state is one of this type's; the pointers are valid for the packet's length and for the frame.</safety>
    private protected abstract unsafe int DecodeFloat(
        nint state,
        byte* packet,
        int packetLength,
        float* pcm,
        int frameSize,
        int redundancy
    );

    /// <summary>Decodes a packet into 16-bit samples.</summary>
    /// <safety>The state is one of this type's; the pointers are valid for the packet's length and for the frame.</safety>
    private protected abstract unsafe int Decode16(
        nint state,
        byte* packet,
        int packetLength,
        short* pcm,
        int frameSize,
        int redundancy
    );

    /// <summary>Decodes a packet into 24-bit samples.</summary>
    /// <safety>The state is one of this type's; the pointers are valid for the packet's length and for the frame.</safety>
    private protected abstract unsafe int DecodeInt24(
        nint state,
        byte* packet,
        int packetLength,
        int* pcm,
        int frameSize,
        int redundancy
    );

    /// <summary>Runs a control without a value.</summary>
    /// <safety>The state is one of this type's.</safety>
    private protected abstract unsafe int Control(nint state, int request);

    /// <summary>Runs a control that takes a value.</summary>
    /// <safety>The state is one of this type's.</safety>
    private protected abstract unsafe int ControlSet(nint state, int request, int value);

    /// <summary>Runs a control that gives a value.</summary>
    /// <safety>The state is one of this type's, and the pointer is valid for a value.</safety>
    private protected abstract unsafe int ControlGet(nint state, int request, int* value);

    // libopus takes an empty packet for a lost one, and one that arrived empty is damaged.
    private static ReadOnlySpan<byte> NotEmpty(ReadOnlySpan<byte> packet) =>
        packet.IsEmpty ? throw new OpusException(OpusError.InvalidPacket) : packet;

    private int Decode(ReadOnlySpan<byte> packet, Span<float> pcm, bool redundancy)
    {
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, both spans are pinned, and the lengths are theirs.
            fixed (byte* data = packet)
            fixed (float* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    DecodeFloat(
                        state.Pointer,
                        data,
                        packet.Length,
                        samples,
                        frameSize,
                        redundancy ? 1 : 0
                    )
                );
            }
        }
    }

    private int Decode(ReadOnlySpan<byte> packet, Span<short> pcm, bool redundancy)
    {
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, both spans are pinned, and the lengths are theirs.
            fixed (byte* data = packet)
            fixed (short* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    Decode16(
                        state.Pointer,
                        data,
                        packet.Length,
                        samples,
                        frameSize,
                        redundancy ? 1 : 0
                    )
                );
            }
        }
    }

    private int Decode(ReadOnlySpan<byte> packet, Span<int> pcm, bool redundancy)
    {
        int frameSize = FrameSize(pcm.Length);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, both spans are pinned, and the lengths are theirs.
            fixed (byte* data = packet)
            fixed (int* samples = pcm)
            {
                return OpusException.ThrowIfError(
                    DecodeInt24(
                        state.Pointer,
                        data,
                        packet.Length,
                        samples,
                        frameSize,
                        redundancy ? 1 : 0
                    )
                );
            }
        }
    }

    private protected int Get(int request)
    {
        int value = 0;
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, and the value is a local.
            _ = OpusException.ThrowIfError(ControlGet(state.Pointer, request, &value));
        }

        return value;
    }

    private protected void Set(int request, int value)
    {
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive.
            _ = OpusException.ThrowIfError(ControlSet(state.Pointer, request, value));
        }
    }

    // libopus conceals and recovers in whole steps of 2.5 ms.
    private protected void ThrowIfNotLossDuration(int samples)
    {
        if (FrameSize(samples) % (SampleRate / 400) != 0)
        {
            throw new ArgumentException("A gap lasts a multiple of 2.5 ms.", "pcm");
        }
    }

    private protected int FrameSize(int samples)
    {
        if (samples % Channels != 0)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{samples} samples do not divide into {Channels} channels."
                ),
                "pcm"
            );
        }

        return samples / Channels;
    }
}
