using System.Globalization;
using System.Security.Cryptography;
using LibOpus.Interop.Model;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class ModelTests(TestContext context)
{
    [TestMethod]
    public void DeepRedundancy_RecoversABurstOfLostPackets()
    {
        const int Lost = 10;
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Voip)
        {
            Bitrate = 48_000,
            PacketLossPercentage = 30,
            DeepRedundancy = TimeSpan.FromSeconds(1),
        };
        encoder.UseModel(OpusStandardModel.Shared);
        Assert.AreEqual(TimeSpan.FromSeconds(1), encoder.DeepRedundancy);
        float[] voice = Voice(frames: 100);
        byte[][] packets = EncodeAll(encoder, voice);

        using OpusDecoder decoder = new(Rate, 1) { Complexity = 5 };
        decoder.UseModel(OpusStandardModel.Shared);
        _ = DecodeAll(decoder, packets[..60]);

        using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared, Rate);
        byte[] next = packets[60 + Lost];
        Assert.IsTrue(reader.Read(next, Lost * Frame));
        Assert.IsGreaterThanOrEqualTo(Lost * Frame, reader.AvailableSamples);
        float[] recovered = new float[Lost * Frame];
        Assert.AreEqual(Lost * Frame, decoder.DecodeDeepRedundancy(reader, recovered));

        // The redundancy carries the sound, not the waveform: what is compared is how loud each frame is.
        using OpusDecoder concealing = new(Rate, 1) { Complexity = 0 };
        _ = DecodeAll(concealing, packets[..60]);
        float[] concealed = new float[Lost * Frame];
        concealing.ConcealLoss(concealed);
        float[] original = voice[(60 * Frame)..((60 + Lost) * Frame)];
        double withRedundancy = LevelError(original, recovered);
        double without = LevelError(original, concealed);
        context.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"level error {withRedundancy:F2} dB with redundancy, {without:F2} dB without"
            )
        );
        Assert.IsLessThan(without / 2, withRedundancy);
        Assert.AreEqual(Frame, decoder.Decode(next, new float[Frame]));
    }

    [TestMethod]
    public void DeepRedundancy_GapLongerThanItReaches_ConcealsTheStart()
    {
        using OpusEncoder encoder = new(Rate, 2, OpusApplication.Voip)
        {
            Bitrate = 48_000,
            PacketLossPercentage = 30,
            DeepRedundancy = TimeSpan.FromMilliseconds(400),
        };
        encoder.UseModel(OpusStandardModel.Shared);
        float[] voice = Voice(frames: 40);
        byte[][] packets = EncodeAll(
            encoder,
            [.. voice.SelectMany(sample => new[] { sample, sample })]
        );
        using OpusDecoder decoder = new(Rate, 2);
        decoder.UseModel(OpusStandardModel.Shared);
        _ = DecodeAll(decoder, packets[..30]);

        using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared, Rate);
        Assert.IsTrue(reader.Read(packets[33], 3 * Frame));
        int reached = reader.AvailableSamples / (Rate / 400) * (Rate / 400);
        Assert.IsGreaterThanOrEqualTo(3 * Frame, reached);
        float[] gap = new float[(reached + Frame) * 2];
        gap.AsSpan().Fill(float.NaN);
        Assert.AreEqual(reached, decoder.DecodeDeepRedundancy(reader, gap));
        Assert.DoesNotContain(float.IsNaN, gap, "the whole gap is filled");
        Assert.AreEqual(3 * Frame, decoder.DecodeDeepRedundancy(reader, new short[3 * Frame * 2]));
        Assert.AreEqual(Frame, decoder.DecodeDeepRedundancy24(reader, new int[Frame * 2]));
        Assert.AreEqual(0, decoder.DecodeDeepRedundancy(reader, Array.Empty<float>()));
        Assert.AreEqual(Frame, decoder.Decode(packets[33], new float[Frame * 2]));
    }

    // libopus alone falls up to 40 ms short of some gaps, and the oldest lost packet would be concealed for nothing.
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(8)]
    [DataRow(11)]
    public void DeepRedundancy_Read_ReachesTheWholeGap(int lost)
    {
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Voip)
        {
            Bitrate = 64_000,
            PacketLossPercentage = 30,
            DeepRedundancy = TimeSpan.FromSeconds(1),
        };
        encoder.UseModel(OpusStandardModel.Shared);
        using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared, Rate);
        foreach (byte[] packet in EncodeAll(encoder, Voice(frames: 80)).Skip(60))
        {
            Assert.IsTrue(reader.Read(packet, lost * Frame));
            Assert.IsGreaterThanOrEqualTo(lost * Frame, reader.AvailableSamples);
        }
    }

    [TestMethod]
    public void DeepRedundancy_OtherRateOrUnevenGap_IsRefused()
    {
        using OpusDecoder decoder = new(Rate, 1);
        using OpusDeepRedundancyDecoder slower = new(OpusStandardModel.Shared, 16_000);
        using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared, Rate);
        Assert.AreEqual(
            "redundancy",
            Assert
                .ThrowsExactly<ArgumentException>(() =>
                    decoder.DecodeDeepRedundancy(slower, new float[Frame])
                )
                .ParamName
        );
        Assert.AreEqual(
            "pcm",
            Assert
                .ThrowsExactly<ArgumentException>(() =>
                    decoder.DecodeDeepRedundancy(reader, new float[Frame - 1])
                )
                .ParamName
        );
        _ = Assert.ThrowsExactly<OpusException>(() => reader.Read([], Frame));
    }

    [TestMethod]
    public void DeepRedundancy_WithoutAModel_AddsNothing()
    {
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Voip)
        {
            PacketLossPercentage = 30,
            DeepRedundancy = TimeSpan.FromSeconds(1),
        };
        byte[][] packets = EncodeAll(encoder, Voice(frames: 30));
        using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared, Rate);
        Assert.IsFalse(reader.Read(packets[^1], Rate));
        Assert.AreEqual(0, reader.AvailableSamples);
        using OpusDecoder decoder = new(Rate, 1);
        Assert.AreEqual(0, decoder.DecodeDeepRedundancy(reader, new float[Frame]));
    }

    [TestMethod]
    [DataRow(6)]
    [DataRow(7)]
    public void SpeechEnhancement_ChangesWhatLowRatesDecodeTo(int complexity)
    {
        using OpusEncoder encoder = new(16_000, 1, OpusApplication.Voip)
        {
            Bitrate = 9_000,
            Bandwidth = OpusBandwidth.Wideband,
            Signal = OpusSignal.Voice,
        };
        byte[][] packets = EncodeAll(encoder, Voice(frames: 50, rate: 16_000));
        using OpusDecoder plain = new(16_000, 1) { Complexity = complexity };
        using OpusDecoder enhanced = new(16_000, 1) { Complexity = complexity };
        enhanced.UseModel(OpusStandardModel.Shared);
        float[] before = DecodeAll(plain, packets);
        float[] after = DecodeAll(enhanced, packets);
        Assert.IsFalse(before.SequenceEqual(after));
        Assert.IsGreaterThan(0.8, Correlation(before, after, 0, 1), "it is still the same speech");
    }

    [TestMethod]
    public void BandwidthExtension_AddsWhatLiesAbove8KHz()
    {
        using OpusEncoder encoder = new(16_000, 1, OpusApplication.Voip)
        {
            Bitrate = 20_000,
            MaxBandwidth = OpusBandwidth.Wideband,
            Signal = OpusSignal.Voice,
        };
        byte[][] packets = EncodeAll(encoder, Voice(frames: 50, rate: 16_000));
        using OpusDecoder plain = new(Rate, 1) { Complexity = 4 };
        using OpusDecoder extended = new(Rate, 1) { Complexity = 4, BandwidthExtension = true };
        extended.UseModel(OpusStandardModel.Shared);
        Assert.IsTrue(extended.BandwidthExtension);
        double before = LevelAbove8KHz(DecodeAll(plain, packets));
        double after = LevelAbove8KHz(DecodeAll(extended, packets));
        extended.Reset();
        Assert.IsGreaterThan(
            before * 3,
            LevelAbove8KHz(DecodeAll(extended, packets)),
            "a reset keeps the model"
        );
        context.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"level above 8 kHz: {before:E2}, extended {after:E2}"
            )
        );
        Assert.IsGreaterThan(before * 3, after);
    }

    [TestMethod]
    public void StandardModel_IsTheSameWhereverItWasBuilt() =>
        Assert.AreEqual(
            "277ba50183fca23db5058d4b98820f6eb4788d724f04dd37613c1a64a27cf803",
            Convert.ToHexStringLower(SHA256.HashData(StandardWeights()))
        );

    [TestMethod]
    public void Model_ServesEveryKindOfCodec()
    {
        using OpusMultistreamEncoder surround = new(
            Rate,
            OpusChannelMapping.Surround(6),
            OpusApplication.Audio
        );
        surround.UseModel(OpusStandardModel.Shared);
        using OpusEncoder center = surround.GetStream(2);
        center.DeepRedundancy = TimeSpan.FromMilliseconds(200);
        using OpusMultistreamDecoder decoder = new(Rate, surround.Mapping) { Complexity = 5 };
        decoder.UseModel(OpusStandardModel.Shared);
        Assert.HasCount(
            5 * Frame * 6,
            DecodeAll(decoder, EncodeAll(surround, Chord(6, frames: 5)))
        );

        using OpusProjectionEncoder projection = new(Rate, 4, OpusApplication.Audio);
        projection.UseModel(OpusStandardModel.Shared);
        using OpusProjectionDecoder unmixing = new(Rate, projection.Mapping);
        unmixing.UseModel(OpusStandardModel.Shared);
        Assert.HasCount(
            5 * Frame * 4,
            DecodeAll(unmixing, EncodeAll(projection, Chord(4, frames: 5)))
        );
    }

    [TestMethod]
    public void Model_Damaged_IsRefusedBeforeLibopusSeesIt()
    {
        byte[] model = StandardWeights();
        _ = Assert.ThrowsExactly<InvalidDataException>(() => new OpusModel([]));
        _ = Assert.ThrowsExactly<InvalidDataException>(() => new OpusModel("not a model at all"u8));
        _ = Assert.ThrowsExactly<InvalidDataException>(() =>
            new OpusModel(model.AsSpan(0, model.Length - 1))
        );
        byte[] negative = [.. model];
        negative.AsSpan(12, 4).Fill(0xFF);
        _ = Assert.ThrowsExactly<InvalidDataException>(() => new OpusModel(negative));
    }

    [TestMethod]
    public void Model_WithoutAnArray_IsRefusedByTheCodec()
    {
        // Whole records, so the file parses, but only the first of them.
        byte[] model = StandardWeights();
        int first =
            64 + System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(model.AsSpan(16));
        OpusModel partial = new(model.AsSpan(0, first));
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Audio);
        _ = Assert.ThrowsExactly<OpusException>(() => encoder.UseModel(partial));
        using OpusDecoder decoder = new(Rate, 1);
        _ = Assert.ThrowsExactly<OpusException>(() => decoder.UseModel(partial));
        _ = Assert.ThrowsExactly<OpusException>(() => new OpusDeepRedundancyDecoder(partial, Rate));
        Assert.AreEqual(
            Frame,
            decoder.Decode(EncodeAll(encoder, Tone(1, frames: 1))[0], new float[Frame])
        );
    }

    [TestMethod]
    public async Task Model_LoadsFromAFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            await File.WriteAllBytesAsync(path, StandardWeights(), context.CancellationToken);
            OpusModel model = await OpusModel.LoadAsync(path, context.CancellationToken);
            using OpusDecoder decoder = new(Rate, 1);
            decoder.UseModel(model);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] StandardWeights()
    {
        ModelWeights weights = OpusStandardModel.Shared.Weights;
        unsafe
        {
            // SAFETY: the shared model lives as long as the process.
            return new ReadOnlySpan<byte>(weights.Pointer, weights.Length).ToArray();
        }
    }

    private static double LevelError(float[] expected, float[] actual)
    {
        double error = 0;
        int frames = expected.Length / Frame;
        for (int f = 0; f < frames; f++)
        {
            error += Math.Abs(
                20
                    * Math.Log10(
                        (Rms(actual.AsSpan(f * Frame, Frame)) + 1e-4)
                            / (Rms(expected.AsSpan(f * Frame, Frame)) + 1e-4)
                    )
            );
        }

        return error / frames;
    }

    // Through a bank of single-frequency filters.
    private static double LevelAbove8KHz(float[] pcm)
    {
        double power = 0;
        for (double frequency = 9_000; frequency < 15_000; frequency += 100)
        {
            double real = 0;
            double imaginary = 0;
            for (int i = 0; i < pcm.Length; i++)
            {
                (double sin, double cos) = Math.SinCos(2 * Math.PI * frequency * i / Rate);
                real += pcm[i] * cos;
                imaginary += pcm[i] * sin;
            }

            power += (real * real) + (imaginary * imaginary);
        }

        return Math.Sqrt(power) / pcm.Length;
    }
}
