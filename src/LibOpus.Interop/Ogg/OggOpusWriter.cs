using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace LibOpus.Interop.Ogg;

/// <summary>
/// Writes an Ogg Opus stream (RFC 7845 on the Ogg container of RFC 3533) into an <see cref="IBufferWriter{T}"/>: the
/// identification and comment headers on pages of their own, then the audio, closed by an end-of-stream page whose granule
/// position trims the encoder's padding. The result plays in browsers as <see cref="OggOpus.MediaType"/>.
/// </summary>
/// <remarks>
/// Packets are encoded straight into the page being built (<see cref="GetPacketSpan"/>, then <see cref="Advance"/>), and
/// each finished page is copied once into the output. Writing packets allocates nothing. One writer writes one logical
/// stream from one thread; a second one with the same output, after <see cref="Finish"/>, chains another stream to it.
/// </remarks>
public sealed class OggOpusWriter : IDisposable
{
    // RFC 3533 section 6: a page has a header of 27 bytes and up to 255 lacing values. Packets gather until a page's body
    // reaches PageTarget, which keeps the header's share small, or until it lasts a second, the most RFC 7845 section 4
    // wants on one page.
    private const int HeaderLength = 27;
    private const int MaxSegments = 255;
    private const int PageTarget = 4096;
    private const int PageDuration = OggOpus.SampleRate;
    private const byte Continued = 0x01;
    private const byte BeginningOfStream = 0x02;
    private const byte EndOfStream = 0x04;

    // A page that ends no packet has no position.
    private const long NoPosition = -1;

    private readonly IBufferWriter<byte> _output;
    private readonly uint _serial;
    private readonly byte[] _header = new byte[HeaderLength + MaxSegments];
    private byte[]? _body;
    private int _start;
    private int _length;
    private int _segmentCount;
    private byte _flags = BeginningOfStream;
    private uint _sequence;
    private long _position;
    private long _pageStart;
    private bool _endsPacket;
    private bool _finished;

    /// <summary>Creates a writer, which writes both headers to <paramref name="output"/> now.</summary>
    /// <param name="output">Where the pages go.</param>
    /// <param name="header">The identification header; <see cref="OggOpusHeader.For"/> makes it from an encoder.</param>
    /// <param name="tags">The comment header; null for one that names libopus and has no tags.</param>
    /// <param name="serial">The logical stream's serial number; a random one when null.</param>
    public OggOpusWriter(
        IBufferWriter<byte> output,
        OggOpusHeader header,
        OggOpusTags? tags = null,
        uint? serial = null
    )
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(header);
        tags ??= new OggOpusTags(OpusLibrary.Version);
        _output = output;
        _serial = serial ?? (uint)RandomNumberGenerator.GetInt32(int.MaxValue);
        Header = header;
        _body = ArrayPool<byte>.Shared.Rent(PageTarget + OpusPacket.MaxFrameBytes);

        header.WriteTo(Reserve(header.Length));
        Commit(header.Length);
        WritePage(position: 0);
        tags.WriteTo(Reserve(tags.Length));
        Commit(tags.Length);
        WritePage(position: 0);
    }

    /// <summary>The identification header written.</summary>
    public OggOpusHeader Header { get; }

    /// <summary>Space for the next packet, inside the page being built. Encode into it, then call <see cref="Advance"/>.</summary>
    /// <param name="length">
    /// The bytes needed at least; the encoder's <see cref="OpusPcmEncoder.MaxPacketBytes"/> holds any packet.
    /// </param>
    /// <returns>The space.</returns>
    public Span<byte> GetPacketSpan(int length = OpusPacket.MaxFrameBytes)
    {
        ObjectDisposedException.ThrowIf(_finished || _body is null, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        // Written now rather than after the packet that filled it, so the last packet is always on the page that ends the
        // stream, whose position may cut into it.
        if (_length - _start >= PageTarget || _position - _pageStart >= PageDuration)
        {
            WritePage(_position);
        }

        return Reserve(length);
    }

    /// <summary>Commits the bytes written into <see cref="GetPacketSpan"/> as one packet.</summary>
    /// <param name="packetLength">The packet's length.</param>
    /// <exception cref="OpusException">The bytes are not an Opus packet.</exception>
    public void Advance(int packetLength)
    {
        ObjectDisposedException.ThrowIf(_finished || _body is null, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(packetLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(packetLength, _body.Length - _length);
        int duration = OpusPacket.GetSampleCount(
            _body.AsSpan(_length, packetLength),
            OggOpus.SampleRate
        );
        Commit(packetLength);
        _position += duration;
    }

    /// <summary>Adds a packet that is already encoded elsewhere; it is copied once, into the page.</summary>
    /// <param name="packet">The packet.</param>
    /// <exception cref="OpusException">The bytes are not an Opus packet.</exception>
    public void WritePacket(ReadOnlySpan<byte> packet)
    {
        ArgumentOutOfRangeException.ThrowIfZero(packet.Length, nameof(packet));
        packet.CopyTo(GetPacketSpan(packet.Length));
        Advance(packet.Length);
    }

    /// <summary>Writes the packets held back for a fuller page, for a listener who waits for them.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_finished || _body is null, this);
        if (_segmentCount > 0)
        {
            WritePage(_position);
        }
    }

    /// <summary>
    /// Writes the last page, marked end of stream. Its granule position ends playback after
    /// <paramref name="sampleCount"/> samples, trimming the encoder's padding in the final packets (RFC 7845 section 4.4).
    /// </summary>
    /// <param name="sampleCount">
    /// The audio's length in samples per channel at 48 kHz; null keeps every decoded sample. What <see cref="Flush"/>
    /// already wrote cannot be trimmed.
    /// </param>
    public void Finish(long? sampleCount = null)
    {
        if (_finished || _body is null)
        {
            return;
        }

        long end = sampleCount is { } count
            ? Math.Clamp(Header.PreSkip + count, _pageStart, _position)
            : _position;
        _flags |= EndOfStream;
        _endsPacket = true;
        WritePage(end);
        _finished = true;
    }

    /// <summary>Returns the page buffer to the pool. Call <see cref="Finish"/> first to end the stream.</summary>
    public void Dispose()
    {
        if (_body is { } body)
        {
            _body = null;
            ArrayPool<byte>.Shared.Return(body);
        }
    }

    private Span<byte> Reserve(int length)
    {
        if (_start == _length)
        {
            _start = 0;
            _length = 0;
        }

        byte[] body = _body!;
        if (body.Length - _length < length)
        {
            byte[] larger = ArrayPool<byte>.Shared.Rent(
                Math.Max(2 * body.Length, _length + length)
            );
            body.AsSpan(0, _length).CopyTo(larger);
            _body = larger;
            ArrayPool<byte>.Shared.Return(body);
        }

        return _body.AsSpan(_length);
    }

    // Lacing (RFC 3533 section 5): 255 for each full segment, then the remainder, which is 0 for a multiple of 255. A
    // packet that finds the page full continues on the next one.
    private void Commit(int length)
    {
        int segments = (length / 255) + 1;
        if (_segmentCount > 0 && _segmentCount + segments > MaxSegments)
        {
            WritePage(_position);
        }

        for (int i = 0; i < segments; i++)
        {
            if (_segmentCount == MaxSegments)
            {
                WritePage(NoPosition);
                _flags |= Continued;
            }

            int segment = Math.Min(length, 255);
            _header[HeaderLength + _segmentCount++] = (byte)segment;
            _length += segment;
            length -= segment;
        }

        _endsPacket = true;
    }

    private void WritePage(long position)
    {
        Span<byte> header = _header.AsSpan(0, HeaderLength + _segmentCount);
        ReadOnlySpan<byte> body = _body.AsSpan(_start, _length - _start);
        "OggS"u8.CopyTo(header);
        header[4] = 0;
        header[5] = _flags;
        BinaryPrimitives.WriteInt64LittleEndian(header[6..], _endsPacket ? position : NoPosition);
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..], _serial);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..], _sequence++);
        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], 0);
        header[26] = (byte)_segmentCount;
        uint crc = OggCrc.Append(OggCrc.Append(0, header), body);
        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], crc);
        _output.Write(header);
        _output.Write(body);
        _pageStart = _position;
        _segmentCount = 0;
        _flags = 0;
        _endsPacket = false;

        // Commit may still have the rest of a packet behind what this page took.
        _start = _length;
    }
}
