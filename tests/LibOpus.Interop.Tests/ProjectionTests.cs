using System.Globalization;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class ProjectionTests
{
    [TestMethod]
    [DataRow(4)]
    [DataRow(6)]
    [DataRow(9)]
    [DataRow(11)]
    [DataRow(16)]
    [DataRow(18)]
    [DataRow(25)]
    [DataRow(27)]
    [DataRow(36)]
    [DataRow(38)]
    public void Ambisonics_MixedIntoStreams_AreUnmixed(int channels)
    {
        using OpusProjectionEncoder encoder = new(Rate, channels, OpusApplication.Audio)
        {
            Bitrate = 128_000 * channels,
        };
        OpusChannelMapping mapping = encoder.Mapping;
        Assert.AreEqual(channels, mapping.Channels);
        Assert.AreEqual((channels + 1) / 2, mapping.StreamCount);
        Assert.AreEqual(channels / 2, mapping.CoupledStreamCount);
        Assert.HasCount(2 * channels * channels, mapping.DemixingMatrix.ToArray());

        using OpusProjectionDecoder decoder = new(Rate, mapping) { Gain = encoder.DemixingGain };
        float[] source = Chord(channels, frames: 20);
        float[] decoded = DecodeAll(decoder, EncodeAll(encoder, source));
        for (int c = 0; c < channels; c++)
        {
            float[] before = Channel(source, c, channels);
            float[] after = Channel(decoded, c, channels);
            Assert.IsGreaterThan(
                0.95,
                Correlation(before, after, encoder.Lookahead, 1),
                string.Create(CultureInfo.InvariantCulture, $"channel {c}")
            );
            Assert.AreEqual(
                1,
                Rms(after.AsSpan(Frame)) / Rms(before),
                0.15,
                string.Create(CultureInfo.InvariantCulture, $"level of channel {c}")
            );
        }
    }

    [TestMethod]
    public void Streams_AreReachable()
    {
        using OpusProjectionEncoder encoder = new(Rate, 4, OpusApplication.Audio)
        {
            Complexity = 2,
        };
        using OpusEncoder stream = encoder.GetStream(1);
        Assert.AreEqual(2, stream.Complexity);
        using OpusProjectionDecoder decoder = new(Rate, encoder.Mapping) { Complexity = 5 };
        using OpusDecoder decoded = decoder.GetStream(1);
        Assert.AreEqual(5, decoded.Complexity);
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => encoder.GetStream(2));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => decoder.GetStream(2));
    }

    [TestMethod]
    public void IntegerSamples_AreCodedToo()
    {
        using OpusProjectionEncoder encoder = new(Rate, 4, OpusApplication.Audio);
        using OpusProjectionDecoder decoder = new(Rate, encoder.Mapping);
        byte[] packet = new byte[encoder.MaxPacketBytes];
        short[] pcm16 = new short[Frame * 4];
        int[] pcm24 = new int[Frame * 4];
        Assert.AreEqual(
            Frame,
            decoder.Decode(packet.AsSpan(0, encoder.Encode(pcm16, packet)), pcm16)
        );
        Assert.AreEqual(
            Frame,
            decoder.Decode24(packet.AsSpan(0, encoder.Encode24(pcm24, packet)), pcm24)
        );
        Assert.AreEqual(encoder.FinalRange, decoder.FinalRange);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(5)]
    [DataRow(49)]
    public void OtherChannelCounts_AreRefused(int channels) =>
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OpusProjectionEncoder(Rate, channels, OpusApplication.Audio)
        );

    [TestMethod]
    public void Decoder_WithoutAMatrix_IsRefused() =>
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            new OpusProjectionDecoder(Rate, OpusChannelMapping.Ambisonics(4))
        );
}
