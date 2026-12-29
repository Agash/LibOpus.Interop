using System.Globalization;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class MultistreamTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    public void Surround_EncodedThenDecoded_KeepsEveryChannelInItsPlace(int channels) =>
        CheckChannels(
            OpusChannelMapping.Surround(channels),
            lowFrequencyChannel: channels >= 6 ? channels - 1 : null
        );

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    [DataRow(6)]
    [DataRow(9)]
    [DataRow(18)]
    public void Ambisonics_EncodedThenDecoded_KeepsEveryChannelInItsPlace(int channels) =>
        CheckChannels(OpusChannelMapping.Ambisonics(channels));

    [TestMethod]
    public void Discrete_EncodedThenDecoded_KeepsEveryChannelInItsPlace() =>
        CheckChannels(OpusChannelMapping.Discrete(11));

    [TestMethod]
    public void OwnMapping_SwapsAndSilencesChannels()
    {
        var swapped = OpusChannelMapping.Create(
            OpusChannelMapping.DiscreteFamily,
            streams: 1,
            coupledStreams: 1,
            [1, 0, OpusChannelMapping.Silence]
        );
        using OpusEncoder encoder = new(Rate, 2, OpusApplication.Audio) { Bitrate = 160_000 };
        using OpusMultistreamDecoder decoder = new(Rate, swapped);
        float[] source = Chord(2, frames: 20);
        float[] decoded = DecodeAll(decoder, EncodeAll(encoder, source));

        Assert.IsGreaterThan(
            0.98,
            Correlation(Channel(source, 0, 2), Channel(decoded, 1, 3), encoder.Lookahead, 1)
        );
        Assert.IsGreaterThan(
            0.98,
            Correlation(Channel(source, 1, 2), Channel(decoded, 0, 3), encoder.Lookahead, 1)
        );
        Assert.AreEqual(0, Rms(Channel(decoded, 2, 3)));
    }

    [TestMethod]
    public void Stream_HasSettingsOfItsOwn_AndOutlivesTheEncoderSafely()
    {
        OpusEncoder first;
        using (
            OpusMultistreamEncoder encoder = new(
                Rate,
                OpusChannelMapping.Surround(6),
                OpusApplication.Audio
            )
        )
        {
            first = encoder.GetStream(0);
            using OpusEncoder center = encoder.GetStream(2);
            center.Complexity = 3;
            Assert.AreEqual(2, first.Channels);
            Assert.AreEqual(1, center.Channels);
            Assert.AreEqual(3, center.Complexity);
            Assert.AreNotEqual(3, first.Complexity);
            _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => encoder.GetStream(4));
            _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => encoder.GetStream(-1));
        }

        // The stream keeps the encoder it belongs to alive.
        Assert.IsGreaterThan(0, first.Lookahead);
        first.Dispose();
        _ = Assert.ThrowsExactly<ObjectDisposedException>(() => first.Lookahead);
    }

    [TestMethod]
    public void DecoderStream_ReportsItsOwnPackets()
    {
        using OpusMultistreamEncoder encoder = new(
            Rate,
            OpusChannelMapping.Surround(3),
            OpusApplication.Audio
        );
        using OpusMultistreamDecoder decoder = new(Rate, encoder.Mapping);
        using OpusDecoder center = decoder.GetStream(1);
        _ = DecodeAll(decoder, EncodeAll(encoder, Chord(3, frames: 3)));
        Assert.AreEqual(1, center.Channels);
        Assert.AreEqual(Frame, center.LastPacketDuration);
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => decoder.GetStream(2));
    }

    [TestMethod]
    public void Controls_ReachEveryStream()
    {
        using OpusMultistreamEncoder encoder = new(
            Rate,
            OpusChannelMapping.Surround(4),
            OpusApplication.Audio
        )
        {
            Complexity = 4,
            MaxBandwidth = OpusBandwidth.Wideband,
            VariableBitrate = false,
        };
        using OpusEncoder second = encoder.GetStream(1);
        Assert.AreEqual(4, second.Complexity);
        Assert.AreEqual(OpusBandwidth.Wideband, second.MaxBandwidth);
        Assert.AreEqual(OpusBandwidth.Wideband, encoder.MaxBandwidth);
        Assert.IsFalse(second.VariableBitrate);

        using OpusMultistreamDecoder decoder = new(Rate, encoder.Mapping)
        {
            Gain = -256,
            Complexity = 6,
        };
        using OpusDecoder stream = decoder.GetStream(1);
        Assert.AreEqual(-256, stream.Gain);
        Assert.AreEqual(6, stream.Complexity);
        Assert.AreEqual(6, decoder.Complexity);
    }

    [TestMethod]
    public void IntegerSamples_AreCodedToo()
    {
        using OpusMultistreamEncoder encoder = new(
            Rate,
            OpusChannelMapping.Surround(6),
            OpusApplication.Audio
        );
        using OpusMultistreamDecoder decoder = new(Rate, encoder.Mapping);
        byte[] packet = new byte[encoder.MaxPacketBytes];
        short[] pcm16 = new short[Frame * 6];
        int[] pcm24 = new int[Frame * 6];
        Assert.AreEqual(
            Frame,
            decoder.Decode(packet.AsSpan(0, encoder.Encode(pcm16, packet)), pcm16)
        );
        Assert.AreEqual(encoder.FinalRange, decoder.FinalRange);
        Assert.AreEqual(
            Frame,
            decoder.Decode24(packet.AsSpan(0, encoder.Encode24(pcm24, packet)), pcm24)
        );
        Assert.AreEqual(encoder.FinalRange, decoder.FinalRange);

        // libopus conceals at most 120 ms of several streams at once.
        short[] gap = new short[10 * Frame * 6];
        gap.AsSpan().Fill(short.MaxValue);
        decoder.ConcealLoss(gap);
        Assert.IsFalse(gap.Contains(short.MaxValue), "the whole gap is filled");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(9)]
    public void Surround_OtherChannelCounts_AreRefused(int channels) =>
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            OpusChannelMapping.Surround(channels)
        );

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(5)]
    [DataRow(226)]
    [DataRow(228)]
    public void Ambisonics_NotASquareOfChannels_AreRefused(int channels) =>
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            OpusChannelMapping.Ambisonics(channels)
        );

    [TestMethod]
    public void Mapping_ContradictingItself_IsRefused()
    {
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            OpusChannelMapping.Create(255, 1, 0, [1])
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() => OpusChannelMapping.Create(255, 1, 0, []));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            OpusChannelMapping.Create(255, 1, 2, [0])
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            OpusChannelMapping.Create(OpusChannelMapping.ProjectionFamily, 1, 0, [0])
        );
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            OpusChannelMapping.Projection(4, 2, 2, new byte[31])
        );
        var projection = OpusChannelMapping.Projection(4, 2, 2, new byte[32]);
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            new OpusMultistreamDecoder(Rate, projection)
        );
    }

    private static void CheckChannels(OpusChannelMapping mapping, int? lowFrequencyChannel = null)
    {
        int channels = mapping.Channels;
        using OpusMultistreamEncoder encoder = new(Rate, mapping, OpusApplication.Audio)
        {
            Bitrate = 96_000 * channels,
        };
        using OpusMultistreamDecoder decoder = new(Rate, mapping);
        float[] source = Chord(channels, frames: 20);
        float[] decoded = DecodeAll(decoder, EncodeAll(encoder, source));

        Assert.HasCount(source.Length, decoded);
        Assert.AreEqual(encoder.FinalRange, decoder.FinalRange);
        for (int c = 0; c < channels; c++)
        {
            // The low-frequency channel is coded without what lies above its range, where this tone is.
            if (c != lowFrequencyChannel)
            {
                double correlation = Correlation(
                    Channel(source, c, channels),
                    Channel(decoded, c, channels),
                    encoder.Lookahead,
                    1
                );
                Assert.IsGreaterThan(
                    0.97,
                    correlation,
                    string.Create(CultureInfo.InvariantCulture, $"channel {c}")
                );
            }
        }
    }
}
