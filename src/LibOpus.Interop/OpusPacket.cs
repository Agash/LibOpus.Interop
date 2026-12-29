using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>What an Opus packet holds, read without decoding it, and its padding.</summary>
public static class OpusPacket
{
    /// <summary>The largest packet a single frame codes to.</summary>
    public const int MaxFrameBytes = 1275;

    /// <summary>The most frames one packet holds: 120 ms in frames of 2.5 ms.</summary>
    public const int MaxFrames = 48;

    /// <summary>The most samples per channel one packet decodes to at 48 kHz: 120 ms. At 96 kHz it is twice that.</summary>
    public const int MaxSamplesPerChannel = 5760;

    /// <summary>The packet's bandpass.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>The bandpass.</returns>
    /// <exception cref="OpusException">The packet is empty or corrupt.</exception>
    public static OpusBandwidth GetBandwidth(ReadOnlySpan<byte> packet)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return (OpusBandwidth)
                    OpusException.ThrowIfError(
                        packet.IsEmpty ? OPUS_INVALID_PACKET : opus_packet_get_bandwidth(data)
                    );
            }
        }
    }

    /// <summary>The channels the packet codes.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>1 or 2.</returns>
    /// <exception cref="OpusException">The packet is empty or corrupt.</exception>
    public static int GetChannelCount(ReadOnlySpan<byte> packet)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(
                    packet.IsEmpty ? OPUS_INVALID_PACKET : opus_packet_get_nb_channels(data)
                );
            }
        }
    }

    /// <summary>The frames in the packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>The frames.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public static int GetFrameCount(ReadOnlySpan<byte> packet)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(opus_packet_get_nb_frames(data, packet.Length));
            }
        }
    }

    /// <summary>The samples per channel the packet decodes to at a sample rate.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="sampleRate">The decoder's rate.</param>
    /// <returns>The samples.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public static int GetSampleCount(ReadOnlySpan<byte> packet, int sampleRate)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(
                    opus_packet_get_nb_samples(data, packet.Length, sampleRate)
                );
            }
        }
    }

    /// <summary>The samples per channel in each of the packet's frames at a sample rate.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="sampleRate">The decoder's rate.</param>
    /// <returns>The samples.</returns>
    /// <exception cref="OpusException">The packet is empty.</exception>
    public static int GetSamplesPerFrame(ReadOnlySpan<byte> packet, int sampleRate)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(
                    packet.IsEmpty
                        ? OPUS_INVALID_PACKET
                        : opus_packet_get_samples_per_frame(data, sampleRate)
                );
            }
        }
    }

    /// <summary>
    /// Whether the packet carries in-band forward error correction (SILK's low-bitrate redundancy) for
    /// the packet before it, which <see cref="OpusPcmDecoder.DecodeForwardErrorCorrection(ReadOnlySpan{byte}, Span{float})"/>
    /// recovers.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <returns>Whether it does.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public static bool HasForwardErrorCorrection(ReadOnlySpan<byte> packet)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, or is known to have a first byte.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(opus_packet_has_lbrr(data, packet.Length)) != 0;
            }
        }
    }

    /// <summary>Finds the frames in a packet.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="frames">Where each frame lies in the packet; <see cref="MaxFrames"/> holds any packet's.</param>
    /// <returns>The frames in the packet.</returns>
    /// <exception cref="OpusException">The packet is corrupt, or has more frames than fit.</exception>
    public static int GetFrames(ReadOnlySpan<byte> packet, Span<Range> frames)
    {
        if (packet.IsEmpty)
        {
            throw new OpusException(OpusError.InvalidPacket);
        }

        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, and both lists have the 48 entries libopus fills
            // at most. It fills in as many as it returns, each inside the packet.
            byte** starts = stackalloc byte*[MaxFrames];
            short* lengths = stackalloc short[MaxFrames];
            fixed (byte* data = packet)
            {
                int count = OpusException.ThrowIfError(
                    opus_packet_parse(data, packet.Length, null, starts, lengths, null)
                );
                if (count > frames.Length)
                {
                    throw new OpusException(OpusError.BufferTooSmall);
                }

                for (int i = 0; i < count; i++)
                {
                    int start = (int)(starts[i] - data);
                    frames[i] = start..(start + lengths[i]);
                }

                return count;
            }
        }
    }

    /// <summary>Pads a packet to the length of its buffer, in place, which hides how much its content varies.</summary>
    /// <param name="buffer">The packet, with room behind it.</param>
    /// <param name="length">The packet's length.</param>
    /// <param name="streams">The streams in the packet: more than 1 for a multistream encoder's.</param>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public static void Pad(Span<byte> buffer, int length, int streams = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(streams);
        unsafe
        {
            // SAFETY: the buffer is pinned, and both lengths lie within it.
            fixed (byte* data = buffer)
            {
                _ = OpusException.ThrowIfError(
                    opus_multistream_packet_pad(data, length, buffer.Length, streams)
                );
            }
        }
    }

    /// <summary>Removes a packet's padding in place, and with it any extension it carries.</summary>
    /// <param name="packet">The packet.</param>
    /// <param name="streams">The streams in the packet: more than 1 for a multistream encoder's.</param>
    /// <returns>The packet's new length.</returns>
    /// <exception cref="OpusException">The packet is corrupt.</exception>
    public static int Unpad(Span<byte> packet, int streams = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(streams);
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length, which only shrinks.
            fixed (byte* data = packet)
            {
                return OpusException.ThrowIfError(
                    opus_multistream_packet_unpad(data, packet.Length, streams)
                );
            }
        }
    }

    // The samples per channel, or 0 for what is not a packet.
    internal static int MeasureSamples(ReadOnlySpan<byte> packet, int sampleRate)
    {
        unsafe
        {
            // SAFETY: the packet is pinned and passed with its length.
            fixed (byte* data = packet)
            {
                return packet.IsEmpty
                    ? 0
                    : Math.Max(0, opus_packet_get_nb_samples(data, packet.Length, sampleRate));
            }
        }
    }
}
