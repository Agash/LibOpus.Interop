using System.Buffers.Binary;

namespace Convert;

// 16-bit PCM in a WAV file, as float samples.
internal static class WavFile
{
    private const int HeaderLength = 44;

    public static async Task<(float[] Pcm, int SampleRate, int Channels)> ReadAsync(
        string path,
        CancellationToken cancellationToken
    )
    {
        byte[] file = await File.ReadAllBytesAsync(path, cancellationToken);
        ReadOnlySpan<byte> rest = file;
        if (rest.Length < 12 || !rest.StartsWith("RIFF"u8) || !rest[8..].StartsWith("WAVE"u8))
        {
            throw new InvalidDataException("That is not a WAV file.");
        }

        rest = rest[12..];
        int channels = 0;
        int sampleRate = 0;
        while (rest.Length >= 8)
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
            ReadOnlySpan<byte> chunk = rest[8..];
            chunk = chunk[..(int)Math.Min(length, (uint)chunk.Length)];
            if (rest.StartsWith("fmt "u8) && chunk.Length >= 16)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                if (BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]) != 16)
                {
                    throw new InvalidDataException("Only 16-bit PCM is read here.");
                }
            }
            else if (rest.StartsWith("data"u8) && channels > 0)
            {
                float[] pcm = new float[chunk.Length / 2 / channels * channels];
                for (int i = 0; i < pcm.Length; i++)
                {
                    pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(chunk[(2 * i)..]) / 32768f;
                }

                return (pcm, sampleRate, channels);
            }

            // Chunks begin at even offsets.
            rest = rest[(int)Math.Min(rest.Length, 8 + (long)length + (length & 1))..];
        }

        throw new InvalidDataException("The WAV file has no audio.");
    }

    // The header for so many bytes of samples.
    public static byte[] CreateHeader(int sampleRate, int channels, long dataLength)
    {
        byte[] header = new byte[HeaderLength];
        uint length = (uint)Math.Min(dataLength, uint.MaxValue - HeaderLength);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), length + HeaderLength - 8);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), sampleRate * channels * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), length);
        return header;
    }
}
