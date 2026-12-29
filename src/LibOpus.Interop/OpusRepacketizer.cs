using System.Buffers;
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// Merges the frames of several packets into one, or splits a packet into several, without decoding (libopus
/// <c>OpusRepacketizer</c>): for a transport that wants fewer or smaller packets than the encoder made.
/// </summary>
/// <remarks>
/// The packets are not copied: their memory stays pinned, and must not change, until <see cref="Clear"/> or
/// <see cref="Dispose"/>. One thread uses a repacketizer at a time.
/// </remarks>
public sealed class OpusRepacketizer : IDisposable
{
    private readonly CodecState _state;
    private readonly MemoryHandle[] _packets = new MemoryHandle[OpusPacket.MaxFrames];
    private int _packetCount;

    /// <summary>Creates an empty repacketizer.</summary>
    public OpusRepacketizer()
    {
        unsafe
        {
            // SAFETY: the result is a new state, or null without memory.
            Native.OpusRepacketizer* state = opus_repacketizer_create();
            if (state is null)
            {
                throw new OpusException(OpusError.AllocationFailed);
            }

            _state = new CodecState((nint)state, Free);
        }
    }

    /// <summary>The frames of the packets added.</summary>
    public int FrameCount
    {
        get
        {
            using CodecState.Lease state = _state.Use();
            unsafe
            {
                // SAFETY: the lease keeps the state alive.
                return opus_repacketizer_get_nb_frames((Native.OpusRepacketizer*)state.Pointer);
            }
        }
    }

    /// <summary>Adds a packet's frames after those already added.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>
    /// False, with nothing added, when the packet is corrupt or cannot join the others: it has another mode, bandpass,
    /// frame duration or channel count, or together they last longer than 120 ms.
    /// </returns>
    public bool TryAdd(ReadOnlyMemory<byte> packet)
    {
        using CodecState.Lease state = _state.Use();
        if (packet.IsEmpty || _packetCount == _packets.Length)
        {
            return false;
        }

        MemoryHandle pinned = packet.Pin();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, and the packet stays pinned while the state points into it.
            if (
                opus_repacketizer_cat(
                    (Native.OpusRepacketizer*)state.Pointer,
                    (byte*)pinned.Pointer,
                    packet.Length
                ) != OPUS_OK
            )
            {
                pinned.Dispose();
                return false;
            }
        }

        _packets[_packetCount++] = pinned;
        return true;
    }

    /// <summary>Writes all the frames as one packet.</summary>
    /// <param name="packet">Where it goes; the sum of the packets added, and two bytes for each frame, hold it.</param>
    /// <returns>The packet's length in bytes.</returns>
    /// <exception cref="OpusException">There are no frames, or the packet does not fit.</exception>
    public int Write(Span<byte> packet) => Write(0, FrameCount, packet);

    /// <summary>Writes some of the frames as one packet.</summary>
    /// <param name="firstFrame">The first one.</param>
    /// <param name="frameCount">How many.</param>
    /// <param name="packet">Where it goes.</param>
    /// <returns>The packet's length in bytes.</returns>
    /// <exception cref="OpusException">There are no such frames, or the packet does not fit.</exception>
    public int Write(int firstFrame, int frameCount, Span<byte> packet)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstFrame);
        ArgumentOutOfRangeException.ThrowIfNegative(frameCount);
        using CodecState.Lease state = _state.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, the packets it points into are pinned, and so is the output.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(
                    opus_repacketizer_out_range(
                        (Native.OpusRepacketizer*)state.Pointer,
                        firstFrame,
                        firstFrame + frameCount,
                        data,
                        packet.Length
                    )
                );
            }
        }
    }

    /// <summary>Drops the frames, for the next packets.</summary>
    public void Clear()
    {
        using (CodecState.Lease state = _state.Use())
        {
            unsafe
            {
                // SAFETY: the lease keeps the state alive.
                _ = opus_repacketizer_init((Native.OpusRepacketizer*)state.Pointer);
            }
        }

        Unpin();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _state.Dispose();
        Unpin();
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state came from opus_repacketizer_create and is freed once by its handle.
            opus_repacketizer_destroy((Native.OpusRepacketizer*)state);
        }
    }

    private void Unpin()
    {
        foreach (ref MemoryHandle packet in _packets.AsSpan(0, _packetCount))
        {
            packet.Dispose();
        }

        _packetCount = 0;
    }
}
