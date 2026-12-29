using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// Reads the deep redundancy (DRED) packets carry: up to a second of the audio before them, at a very low rate, from which
/// a decoder recovers a burst of lost packets. An encoder adds it with <see cref="OpusEncoder.DeepRedundancy"/>.
/// </summary>
public sealed class OpusDeepRedundancyDecoder : IDisposable
{
    private readonly CodecState _state;

    /// <summary>Creates a decoder.</summary>
    /// <param name="model">The weights.</param>
    /// <exception cref="OpusException">The model is not one of this libopus version.</exception>
    public OpusDeepRedundancyDecoder(OpusModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        unsafe
        {
            // SAFETY: the error is a local, and the new state keeps the weights alive.
            int error;
            Native.OpusDREDDecoder* state = opus_dred_decoder_create(&error);
            _ = OpusException.ThrowIfError(error);
            _state = new CodecState((nint)state, Free);
            _state.Keep(model.Weights);
            OpusModel.ThrowIfRefused(
                opus_interop_dred_decoder_ctl_set_blob(
                    state,
                    OPUS_SET_DNN_BLOB_REQUEST,
                    model.Weights.Pointer,
                    model.Weights.Length
                )
            );
        }
    }

    /// <summary>Reads a packet's redundancy.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="redundancy">Where it goes; what it held is replaced.</param>
    /// <param name="maxSamples">
    /// The most samples per channel needed, such as the length of the gap; less costs less. Up to a second.
    /// </param>
    /// <param name="sampleRate">The rate of the sample counts, which is the rate of the decoder that will play them.</param>
    /// <param name="deferProcessing">
    /// Whether the costly part waits for <see cref="Process"/>, for a packet that may turn out not to be needed.
    /// </param>
    /// <returns>Whether the packet carries any.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public bool Read(
        ReadOnlySpan<byte> packet,
        OpusDeepRedundancy redundancy,
        int maxSamples,
        int sampleRate,
        bool deferProcessing = false
    )
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSamples);
        OpusFormat.Check(sampleRate);
        maxSamples = Math.Min(maxSamples, 2 * sampleRate);
        redundancy.Set(available: 0, silent: 0, ready: false);
        if (packet.IsEmpty)
        {
            throw new OpusException(OpusError.InvalidPacket);
        }

        using CodecState.Lease state = _state.Use();
        using CodecState.Lease target = redundancy.State.Use();
        int silent;
        int available;
        unsafe
        {
            // SAFETY: the leases keep both states alive, the packet is pinned, and the rest are locals.
            fixed (byte* data = packet)
            {
                available = OpusException.ThrowIfError(
                    opus_dred_parse(
                        (Native.OpusDREDDecoder*)state.Pointer,
                        (Native.OpusDRED*)target.Pointer,
                        data,
                        packet.Length,
                        maxSamples,
                        sampleRate,
                        &silent,
                        deferProcessing ? 1 : 0
                    )
                );
            }
        }

        redundancy.Set(available, silent, available > 0 && !deferProcessing);
        return available > 0;
    }

    /// <summary>Does the part of <see cref="Read"/> that was deferred.</summary>
    /// <param name="redundancy">What <see cref="Read"/> filled.</param>
    /// <exception cref="OpusException">Nothing was read into it.</exception>
    public void Process(OpusDeepRedundancy redundancy)
    {
        ArgumentNullException.ThrowIfNull(redundancy);
        if (redundancy.AvailableSamples == 0)
        {
            throw new OpusException(OpusError.BadArgument);
        }

        using CodecState.Lease state = _state.Use();
        using CodecState.Lease target = redundancy.State.Use();
        unsafe
        {
            // SAFETY: the leases keep both states alive; the source may be the target.
            _ = OpusException.ThrowIfError(
                opus_dred_process(
                    (Native.OpusDREDDecoder*)state.Pointer,
                    (Native.OpusDRED*)target.Pointer,
                    (Native.OpusDRED*)target.Pointer
                )
            );
        }

        redundancy.Set(redundancy.AvailableSamples, redundancy.SilentSamples, ready: true);
    }

    /// <inheritdoc/>
    public void Dispose() => _state.Dispose();

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state came from opus_dred_decoder_create and is freed once by its handle.
            opus_dred_decoder_destroy((Native.OpusDREDDecoder*)state);
        }
    }
}
