namespace LibOpus.Interop.Tests;

// Audio to code and ways to compare it: 48 kHz in frames of 20 ms.
internal static class Signals
{
    public const int Rate = 48_000;
    public const int Frame = 960;

    public static float[] Tone(int channels, int frames, double frequency = 440)
    {
        float[] samples = new float[frames * Frame * channels];
        for (int i = 0; i < frames * Frame; i++)
        {
            float value = (float)(0.4 * Math.Sin(2 * Math.PI * frequency * i / Rate));
            for (int c = 0; c < channels; c++)
            {
                samples[(i * channels) + c] = value;
            }
        }

        return samples;
    }

    public static float[] Noise(int frames)
    {
        Random random = new(7);
        return
        [
            .. Enumerable
                .Range(0, frames * Frame)
                .Select(_ => (float)((random.NextDouble() * 2) - 1) * 0.5f),
        ];
    }

    // The correlation of the source with the decoded signal shifted back by the delay, past the first
    // frame, where the encoder is still settling.
    public static double Correlation(float[] source, float[] decoded, int delay, int channels)
    {
        double sum = 0;
        double a = 0;
        double b = 0;
        for (int i = Frame * channels; i + delay < decoded.Length; i++)
        {
            sum += source[i] * decoded[i + delay];
            a += source[i] * source[i];
            b += decoded[i + delay] * decoded[i + delay];
        }

        return sum / Math.Sqrt(a * b);
    }

    public static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float sample in samples)
        {
            sum += sample * sample;
        }

        return Math.Sqrt(sum / samples.Length);
    }

    // A tone of its own frequency for each channel.
    public static float[] Chord(int channels, int frames, int rate = Rate)
    {
        int perChannel = frames * (rate / 50);
        float[] samples = new float[perChannel * channels];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(
                0.3 * Math.Sin(2 * Math.PI * (300 + (110 * (i % channels))) * (i / channels) / rate)
            );
        }

        return samples;
    }

    public static float[] Channel(float[] samples, int channel, int channels) =>
        [.. samples.Where((_, i) => i % channels == channel)];

    // Something with the pitch, harmonics and syllables of a voice, which the speech models take for one.
    public static float[] Voice(int frames, int rate = Rate)
    {
        float[] samples = new float[frames * (rate / 50)];
        double phase = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double time = (double)i / rate;
            double pitch = 140 + (25 * Math.Sin(2 * Math.PI * 1.7 * time));
            phase += 2 * Math.PI * pitch / rate;
            double value = 0;
            for (int harmonic = 1; harmonic <= 24; harmonic++)
            {
                double frequency = harmonic * pitch;
                double formants =
                    Math.Exp(-Math.Pow((frequency - 600) / 250, 2))
                    + (0.5 * Math.Exp(-Math.Pow((frequency - 1500) / 350, 2)));
                value += (0.05 + formants) * Math.Sin(harmonic * phase);
            }

            samples[i] = (float)(0.12 * value * (0.55 + (0.45 * Math.Sin(2 * Math.PI * 3 * time))));
        }

        return samples;
    }

    // Encodes whole 20 ms frames.
    public static byte[][] EncodeAll(OpusPcmEncoder encoder, float[] pcm)
    {
        int frame = encoder.SampleRate / 50 * encoder.Channels;
        byte[] packet = new byte[encoder.MaxPacketBytes];
        byte[][] packets = new byte[pcm.Length / frame][];
        for (int f = 0; f < packets.Length; f++)
        {
            packets[f] = packet[..encoder.Encode(pcm.AsSpan(f * frame, frame), packet)];
        }

        return packets;
    }

    public static float[] DecodeAll(OpusPcmDecoder decoder, IEnumerable<byte[]> packets)
    {
        float[] pcm = new float[decoder.SampleRate / 50 * decoder.Channels];
        List<float> decoded = [];
        foreach (byte[] packet in packets)
        {
            int samples = decoder.Decode(packet, pcm);
            decoded.AddRange(pcm.AsSpan(0, samples * decoder.Channels));
        }

        return [.. decoded];
    }
}
