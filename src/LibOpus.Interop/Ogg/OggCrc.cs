using System.Buffers.Binary;

namespace LibOpus.Interop.Ogg;

// The Ogg page checksum (RFC 3533 section 6): CRC-32 with polynomial 0x04C11DB7, initial value 0, no reflection and no
// final XOR, eight bytes per step (slicing-by-8).
internal static class OggCrc
{
    private static readonly uint[] _tables = BuildTables();

    // The checksum of data that follows data whose checksum is crc.
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<uint> t = _tables;
        while (data.Length >= 8)
        {
            uint high = crc ^ BinaryPrimitives.ReadUInt32BigEndian(data);
            uint low = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            crc =
                t[(7 * 256) + (int)(high >> 24)]
                ^ t[(6 * 256) + (int)((high >> 16) & 0xFF)]
                ^ t[(5 * 256) + (int)((high >> 8) & 0xFF)]
                ^ t[(4 * 256) + (int)(high & 0xFF)]
                ^ t[(3 * 256) + (int)(low >> 24)]
                ^ t[(2 * 256) + (int)((low >> 16) & 0xFF)]
                ^ t[256 + (int)((low >> 8) & 0xFF)]
                ^ t[(int)(low & 0xFF)];
            data = data[8..];
        }

        foreach (byte value in data)
        {
            crc = (crc << 8) ^ t[(int)((crc >> 24) ^ value)];
        }

        return crc;
    }

    private static uint[] BuildTables()
    {
        uint[] tables = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int bit = 0; bit < 8; bit++)
            {
                r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            }

            tables[i] = r;
        }

        for (int k = 1; k < 8; k++)
        {
            for (int i = 0; i < 256; i++)
            {
                uint previous = tables[((k - 1) * 256) + i];
                tables[(k * 256) + i] = (previous << 8) ^ tables[(int)(previous >> 24)];
            }
        }

        return tables;
    }
}
