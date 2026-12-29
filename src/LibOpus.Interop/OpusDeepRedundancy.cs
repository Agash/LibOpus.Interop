using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// The deep redundancy (DRED) of one packet, read by an <see cref="OpusDeepRedundancyDecoder"/> and played by
/// <see cref="OpusDecoder.DecodeDeepRedundancy(OpusDeepRedundancy, int, Span{float})"/>. One instance serves packet after
/// packet.
/// </summary>
public sealed class OpusDeepRedundancy : IDisposable
{
    /// <summary>Creates an empty one.</summary>
    public OpusDeepRedundancy()
    {
        unsafe
        {
            // SAFETY: the error is a local.
            int error;
            Native.OpusDRED* state = opus_dred_alloc(&error);
            _ = OpusException.ThrowIfError(error);
            State = new CodecState((nint)state, Free);
        }
    }

    /// <summary>
    /// How far back the audio reaches, in samples per channel before the packet's own, at the rate it was read with; 0
    /// when the packet carried none.
    /// </summary>
    public int AvailableSamples { get; private set; }

    /// <summary>The samples per channel just before the packet's own audio that the redundancy leaves out as silent.</summary>
    public int SilentSamples { get; private set; }

    internal CodecState State { get; }

    private bool IsReady { get; set; }

    /// <inheritdoc/>
    public void Dispose() => State.Dispose();

    internal void Set(int available, int silent, bool ready)
    {
        AvailableSamples = available;
        SilentSamples = silent;
        IsReady = ready;
    }

    internal void ThrowIfNotReady()
    {
        if (!IsReady)
        {
            throw new InvalidOperationException(
                "There is no redundancy to decode: the packet carried none, or it has not been processed."
            );
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state came from opus_dred_alloc and is freed once by its handle.
            opus_dred_free((Native.OpusDRED*)state);
        }
    }
}
