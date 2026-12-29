using System.Globalization;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class ResamplerTests
{
    [TestMethod]
    [DataRow(44_100, 48_000)]
    [DataRow(48_000, 44_100)]
    [DataRow(22_050, 48_000)]
    [DataRow(48_000, 16_000)]
    [DataRow(8_000, 48_000)]
    [DataRow(192_000, 48_000)]
    [DataRow(44_099, 48_000)]
    public void Tones_BelowTheLowerHalf_ComeOutExactlyInPlace(int from, int to)
    {
        double half = Math.Min(from, to) / 2.0;
        foreach (double fraction in new[] { 0.05, 0.5, 0.9 })
        {
            double frequency = fraction * half;
            float[] output = Convert(new OpusResampler(from, to, 1), Sine(from, frequency, from));
            Assert.HasCount(to, output);
            double error = 0;
            for (int i = to / 10; i < to * 9 / 10; i++)
            {
                double expected = 0.5 * Math.Sin(2 * Math.PI * frequency * i / to);
                error = Math.Max(error, Math.Abs(output[i] - expected));
            }

            Assert.IsLessThan(
                1e-4,
                error,
                string.Create(CultureInfo.InvariantCulture, $"{frequency} Hz")
            );
        }
    }

    [TestMethod]
    [DataRow(48_000, 44_100)]
    [DataRow(48_000, 16_000)]
    [DataRow(96_000, 8_000)]
    public void Tones_AboveTheOutputsHalf_AreGone(int from, int to)
    {
        float[] output = Convert(new OpusResampler(from, to, 1), Sine(from, 1.1 * to / 2, from));
        Assert.IsLessThan(2e-5, Rms(output.AsSpan(to / 10, to * 8 / 10)));
    }

    [TestMethod]
    public void Input_InPiecesOfAnySize_GivesTheSame()
    {
        float[] input = [.. Noise(20).Take((20 * Frame) - 34)];
        OpusResampler resampler = new(44_100, 48_000, 2);
        float[] whole = Convert(resampler, input);
        Random random = new(3);
        List<float> pieces = [];
        for (int start = 0; start < input.Length; )
        {
            int length = Math.Min(input.Length - start, 2 * random.Next(0, 3000));
            float[] piece = new float[resampler.GetMaxOutput(length / 2) * 2];
            pieces.AddRange(
                piece.AsSpan(0, resampler.Resample(input.AsSpan(start, length), piece) * 2)
            );
            start += length;
        }

        float[] rest = new float[resampler.GetMaxOutput(0) * 2];
        pieces.AddRange(rest.AsSpan(0, resampler.Flush(rest) * 2));
        Assert.AreSequenceEqual(whole, pieces);
    }

    [TestMethod]
    public void Channels_StayApart()
    {
        float[] input = Chord(3, frames: 20);
        float[] output = Convert(new OpusResampler(Rate, 24_000, 3), input);
        for (int c = 0; c < 3; c++)
        {
            float[] alone = Convert(new OpusResampler(Rate, 24_000, 1), Channel(input, c, 3));
            Assert.AreSequenceEqual(alone, Channel(output, c, 3));
        }
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 2)]
    [DataRow(441, 480)]
    [DataRow(442, 482)]
    public void Length_IsWhatTheRatesMakeIt(int input, int expected)
    {
        OpusResampler resampler = new(44_100, 48_000, 1);
        Assert.HasCount(expected, Convert(resampler, new float[input]));
        Assert.HasCount(expected, Convert(resampler, new float[input]), "flushing starts over");
    }

    [TestMethod]
    public void EqualRates_ChangeNothing()
    {
        float[] input = Noise(3);
        Assert.AreSequenceEqual(input, Convert(new OpusResampler(Rate, Rate, 1), input));
    }

    [TestMethod]
    public void Resample_AllocatesNothing()
    {
        OpusResampler resampler = new(44_100, 48_000, 2);
        float[] input = new float[882 * 2];
        float[] output = new float[resampler.GetMaxOutput(882) * 2];
        _ = resampler.Resample(input, output);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            _ = resampler.Resample(input, output);
        }

        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void Misuse_IsRefused_AndTakesNothingIn()
    {
        OpusResampler resampler = new(44_100, 48_000, 2);
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            resampler.Resample(new float[3], new float[100])
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            resampler.Resample(new float[2000], new float[10])
        );
        Assert.AreEqual(0, resampler.Flush([]));
        _ = resampler.Resample(new float[200], new float[400]);
        _ = Assert.ThrowsExactly<ArgumentException>(() => resampler.Flush([]));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OpusResampler(0, Rate, 1));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OpusResampler(Rate, 0, 1));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OpusResampler(Rate, Rate, 0)
        );
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OpusResampler(Rate, 100, 1)
        );
    }

    private static float[] Convert(OpusResampler resampler, float[] input)
    {
        int channels = resampler.Channels;
        float[] output = new float[
            (resampler.GetMaxOutput(input.Length / channels) + resampler.GetMaxOutput(0)) * channels
        ];
        int written = resampler.Resample(input, output) * channels;
        written += resampler.Flush(output.AsSpan(written)) * channels;
        return output[..written];
    }

    private static float[] Sine(int length, double frequency, int rate) =>
        [
            .. Enumerable
                .Range(0, length)
                .Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * frequency * i / rate))),
        ];
}
