using System.Buffers.Binary;

namespace LibOpus.Interop.Ogg;

// A page as it lies in the buffer it was read into (RFC 3533 section 6), valid until the next one is read.
internal readonly struct OggPage(ReadOnlyMemory<byte> data, long offset)
{
    public const int HeaderLength = 27;

    // 27 bytes, 255 lacing values, and 255 segments of 255 bytes.
    public const int MaxLength = HeaderLength + 255 + (255 * 255);

    // The granule position of a page that ends no packet.
    public const long NoGranule = -1;

    public static ReadOnlySpan<byte> Capture => "OggS"u8;

    // Where the page starts in the stream, and where the next one does.
    public long Offset { get; } = offset;

    public long End => Offset + data.Length;

    public bool IsContinued => (data.Span[5] & 0x01) != 0;

    public bool IsBeginning => (data.Span[5] & 0x02) != 0;

    public bool IsEnd => (data.Span[5] & 0x04) != 0;

    public long Granule => BinaryPrimitives.ReadInt64LittleEndian(data.Span[6..]);

    public uint Serial => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[14..]);

    public uint Sequence => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[18..]);

    public ReadOnlySpan<byte> Lacing => data.Span.Slice(HeaderLength, data.Span[26]);

    public ReadOnlyMemory<byte> Body => data[(HeaderLength + data.Span[26])..];

    // The length of the page that starts with these bytes; 0 when more are needed to tell, -1 when it is not a page.
    public static int Measure(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderLength)
        {
            return 0;
        }

        if (!bytes.StartsWith(Capture) || bytes[4] != 0)
        {
            return -1;
        }

        int length = HeaderLength + bytes[26];
        if (bytes.Length < length)
        {
            return 0;
        }

        foreach (byte segment in bytes[HeaderLength..length])
        {
            length += segment;
        }

        return length;
    }

    public static bool IsIntact(ReadOnlySpan<byte> page)
    {
        // The checksum is computed with its own field as zero.
        ReadOnlySpan<byte> zero = [0, 0, 0, 0];
        uint crc = OggCrc.Append(0, page[..22]);
        crc = OggCrc.Append(crc, zero);
        return OggCrc.Append(crc, page[26..])
            == BinaryPrimitives.ReadUInt32LittleEndian(page[22..]);
    }
}
