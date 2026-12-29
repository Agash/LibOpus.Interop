using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class QualityExtensionTests
{
    [TestMethod]
    public void At96KHz_KeepsWhatLiesAbove24KHz()
    {
        const int HighRate = 96_000;
        float[] source = new float[HighRate / 50 * 20];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 30_000 * i / HighRate));
        }

        using OpusEncoder encoder = new(HighRate, 1, OpusApplication.Audio)
        {
            Bitrate = 500_000,
            QualityExtension = true,
        };
        Assert.IsTrue(encoder.QualityExtension);
        byte[][] packets = EncodeAll(encoder, source);
        using OpusDecoder decoder = new(HighRate, 1);
        float[] decoded = DecodeAll(decoder, packets);
        Assert.IsGreaterThan(0.95, Correlation(source, decoded, encoder.Lookahead, 1));

        // A decoder that skips the extension has only Opus's own 20 kHz.
        using OpusDecoder plain = new(HighRate, 1) { ExtensionsIgnored = true };
        Assert.IsTrue(plain.ExtensionsIgnored);
        Assert.IsLessThan(0.05, Rms(DecodeAll(plain, packets)));
    }

    [TestMethod]
    public void LargestPackets_FitWhatTheEncoderSaysTheyNeed()
    {
        using OpusEncoder encoder = new(Rate, 2, OpusApplication.Audio)
        {
            Bitrate = OpusPcmEncoder.MaxBitrate,
            QualityExtension = true,
        };
        byte[] packet = new byte[encoder.MaxPacketBytes];
        float[] noise = [.. Noise(6).SelectMany(static s => new[] { s, -s })];
        int length = encoder.Encode(noise, packet);
        Assert.IsGreaterThan(6 * OpusPacket.MaxFrameBytes, length);
        using OpusDecoder decoder = new(Rate, 2);
        Assert.AreEqual(
            6 * Frame,
            decoder.Decode(packet.AsSpan(0, length), new float[6 * Frame * 2])
        );
        Assert.AreEqual(encoder.FinalRange, decoder.FinalRange);
    }
}
