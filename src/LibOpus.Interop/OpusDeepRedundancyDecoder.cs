using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// Reads the deep redundancy (DRED) packets carry: up to a second of the audio before them, at a very low rate, from which
/// <see cref="OpusDecoder.DecodeDeepRedundancy(OpusDeepRedundancyDecoder, Span{float})"/> fills a burst of lost packets.
/// An encoder adds it with <see cref="OpusEncoder.DeepRedundancy"/>.
/// </summary>
/// <remarks>
/// It holds the redundancy of the last packet read, and is used from one thread at a time. Reading only
/// parses; the weights run when a decoder first uses it.
/// </remarks>
public sealed class OpusDeepRedundancyDecoder : IDisposable
{
    private readonly CodecState _state;
    private readonly CodecState _redundancy;
    private bool _isProcessed;

    /// <summary>Creates a decoder.</summary>
    /// <param name="model">The weights.</param>
    /// <param name="sampleRate">The rate of the <see cref="OpusDecoder"/> that will play the audio.</param>
    /// <exception cref="OpusException">The model is not one of this libopus version.</exception>
    public OpusDeepRedundancyDecoder(OpusModel model, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(model);
        OpusFormat.Check(sampleRate);
        SampleRate = sampleRate;
        _state = CreateState(model);
        try
        {
            _redundancy = CreateRedundancy();
        }
        catch
        {
            _state.Dispose();
            throw;
        }
    }

    /// <summary>The rate the samples are counted at.</summary>
    public int SampleRate { get; }

    /// <summary>
    /// How far back the audio of the last packet read reaches, in samples per channel before the packet's own; 0 when it
    /// carried none.
    /// </summary>
    public int AvailableSamples { get; private set; }

    /// <summary>The samples per channel just before the packet's own audio that the redundancy leaves out as silent.</summary>
    public int SilentSamples { get; private set; }

    /// <summary>Reads a packet's redundancy, which replaces that of the packet before.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="maxSamples">
    /// The most samples per channel needed, such as the length of the gap; less costs less. Up to a second.
    /// </param>
    /// <returns>Whether the packet carries any.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public bool Read(ReadOnlySpan<byte> packet, int maxSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSamples);
        AvailableSamples = 0;
        SilentSamples = 0;
        _isProcessed = false;
        if (packet.IsEmpty)
        {
            throw new OpusException(OpusError.InvalidPacket);
        }

        maxSamples = Math.Min(maxSamples, 2 * SampleRate);
        int available = Parse(packet, maxSamples);
        if (available > 0 && available < maxSamples)
        {
            // libopus counts what it is asked for from the end of the redundancy, which can lie up to a packet before
            // the packet's own audio, and rounds to blocks of 40 ms. Asking for the difference and a block with its
            // rounding more reaches as far as needed, when the packet does.
            int block = SampleRate / 20;
            available = Parse(packet, maxSamples + (maxSamples - available) + block);
        }

        AvailableSamples = available;
        return available > 0;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _state.Dispose();
        _redundancy.Dispose();
    }

    // The redundancy, ready to be played. There is some: what holds none has no available samples.
    internal CodecState.Lease Process()
    {
        CodecState.Lease redundancy = _redundancy.Use();
        if (_isProcessed)
        {
            return redundancy;
        }

        try
        {
            using CodecState.Lease state = _state.Use();
            unsafe
            {
                // SAFETY: the leases keep both states alive; the source may be the target.
                _ = OpusException.ThrowIfError(
                    opus_dred_process(
                        (Native.OpusDREDDecoder*)state.Pointer,
                        (Native.OpusDRED*)redundancy.Pointer,
                        (Native.OpusDRED*)redundancy.Pointer
                    )
                );
            }
        }
        catch
        {
            redundancy.Dispose();
            throw;
        }

        _isProcessed = true;
        return redundancy;
    }

    private int Parse(ReadOnlySpan<byte> packet, int maxSamples)
    {
        using CodecState.Lease state = _state.Use();
        using CodecState.Lease target = _redundancy.Use();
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
                        SampleRate,
                        &silent,
                        defer_processing: 1
                    )
                );
            }
        }

        SilentSamples = silent;
        return available;
    }

    private static CodecState CreateState(OpusModel model)
    {
        unsafe
        {
            // SAFETY: the error is a local, and the new state keeps the weights alive.
            int error;
            Native.OpusDREDDecoder* created = opus_dred_decoder_create(&error);
            _ = OpusException.ThrowIfError(error);
            CodecState state = new((nint)created, Free);
            try
            {
                state.Keep(model.Weights);
                OpusModel.ThrowIfRefused(
                    opus_interop_dred_decoder_ctl_set_blob(
                        created,
                        OPUS_SET_DNN_BLOB_REQUEST,
                        model.Weights.Pointer,
                        model.Weights.Length
                    )
                );
                return state;
            }
            catch
            {
                state.Dispose();
                throw;
            }
        }
    }

    private static CodecState CreateRedundancy()
    {
        unsafe
        {
            // SAFETY: the error is a local.
            int error;
            Native.OpusDRED* created = opus_dred_alloc(&error);
            _ = OpusException.ThrowIfError(error);
            return new CodecState((nint)created, FreeRedundancy);
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state came from opus_dred_decoder_create and is freed once by its handle.
            opus_dred_decoder_destroy((Native.OpusDREDDecoder*)state);
        }
    }

    private static void FreeRedundancy(nint state)
    {
        unsafe
        {
            // SAFETY: the state came from opus_dred_alloc and is freed once by its handle.
            opus_dred_free((Native.OpusDRED*)state);
        }
    }
}
