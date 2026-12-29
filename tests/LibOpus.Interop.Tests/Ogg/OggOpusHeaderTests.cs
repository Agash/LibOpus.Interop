using LibOpus.Interop.Ogg;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests.Ogg;

[TestClass]
public sealed class OggOpusHeaderTests
{
    [TestMethod]
    public void For_EveryEncoder_SurvivesBeingWrittenAndRead()
    {
        using OpusEncoder mono = new(24_000, 1, OpusApplication.Voip);
        using OpusMultistreamEncoder surround = new(
            Rate,
            OpusChannelMapping.Surround(6),
            OpusApplication.Audio
        );
        using OpusProjectionEncoder projection = new(Rate, 9, OpusApplication.Audio);
        foreach (OpusPcmEncoder encoder in new OpusPcmEncoder[] { mono, surround, projection })
        {
            var header = OggOpusHeader.For(encoder);
            OggOpusHeader read = RoundTrip(header);
            Assert.AreEqual(encoder.Lookahead * Rate / encoder.SampleRate, read.PreSkip);
            Assert.AreEqual(encoder.SampleRate, read.InputSampleRate);
            Assert.AreEqual(header.OutputGain, read.OutputGain);
            Assert.AreEqual(header.Mapping.Family, read.Mapping.Family);
            Assert.AreEqual(encoder.Channels, read.Mapping.Channels);
            Assert.AreEqual(header.Mapping.StreamCount, read.Mapping.StreamCount);
            Assert.AreEqual(header.Mapping.CoupledStreamCount, read.Mapping.CoupledStreamCount);
            Assert.AreSequenceEqual(header.Mapping.Table.ToArray(), read.Mapping.Table.ToArray());
            Assert.AreSequenceEqual(
                header.Mapping.DemixingMatrix.ToArray(),
                read.Mapping.DemixingMatrix.ToArray()
            );
            using OpusPcmDecoder decoder = read.CreateDecoder(24_000);
            Assert.AreEqual(encoder.Channels, decoder.Channels);
            Assert.AreEqual(24_000, decoder.SampleRate);
            Assert.AreEqual(header.OutputGain, decoder.Gain);
        }
    }

    [TestMethod]
    public void Parse_LaterMinorVersion_IsRead_AndMajorIsRefused()
    {
        byte[] header = Write(new OggOpusHeader(OpusChannelMapping.Stereo, 312, 44_100, -512));
        header[8] = 0x0F;
        Assert.AreEqual(-512, OggOpusHeader.Parse(header).OutputGain);
        header[8] = 0x10;
        _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusHeader.Parse(header));
    }

    [TestMethod]
    public void Parse_Damaged_IsRefused()
    {
        byte[] stereo = Write(new OggOpusHeader(OpusChannelMapping.Stereo, 312));
        _ = Assert.ThrowsExactly<InvalidDataException>(() =>
            OggOpusHeader.Parse(stereo.AsSpan(0, 18))
        );
        stereo[9] = 3;
        _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusHeader.Parse(stereo));

        byte[] surround = Write(new OggOpusHeader(OpusChannelMapping.Surround(6), 312));
        for (int length = 19; length < surround.Length; length++)
        {
            byte[] cut = surround[..length];
            _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusHeader.Parse(cut));
        }

        surround[21] = 6;
        _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusHeader.Parse(surround));
        surround[9] = 0;
        _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusHeader.Parse(surround));
    }

    [TestMethod]
    public void Create_OutOfRange_IsRefused()
    {
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OggOpusHeader(OpusChannelMapping.Mono, -1)
        );
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OggOpusHeader(OpusChannelMapping.Mono, 65_536)
        );
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OggOpusHeader(OpusChannelMapping.Mono, 0, outputGain: 40_000)
        );
    }

    [TestMethod]
    public void Tags_SurviveBeingWrittenAndRead()
    {
        OggOpusTags tags = new(
            "encoder",
            new KeyValuePair<string, string>("TITLE", "Grüße = 你好"),
            new KeyValuePair<string, string>("artist", "One"),
            new KeyValuePair<string, string>("ARTIST", "Two"),
            new KeyValuePair<string, string>("R128_TRACK_GAIN", "-573"),
            new KeyValuePair<string, string>("R128_ALBUM_GAIN", "loud")
        );
        byte[] packet = new byte[tags.Length];
        tags.WriteTo(packet);
        var read = OggOpusTags.Parse(packet);
        Assert.AreEqual("encoder", read.Vendor);
        Assert.AreSequenceEqual(tags.Comments, read.Comments);
        Assert.AreSequenceEqual(["One", "Two"], read.GetValues("Artist"));
        Assert.AreEqual("Grüße = 你好", read.GetValues("title").Single());
        Assert.AreEqual(-573, read.TrackGain);
        Assert.IsNull(read.AlbumGain);
        for (int length = 0; length < packet.Length; length++)
        {
            byte[] cut = packet[..length];
            _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusTags.Parse(cut));
        }
    }

    [TestMethod]
    public void Tags_WithAnImpossibleCount_AreRefusedWithoutAllocating()
    {
        byte[] packet = [.. "OpusTags"u8, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF];
        _ = Assert.ThrowsExactly<InvalidDataException>(() => OggOpusTags.Parse(packet));
    }

    [TestMethod]
    public void Tags_MalformedComment_IsLeftOut()
    {
        byte[] packet =
        [
            .. "OpusTags"u8,
            0,
            0,
            0,
            0,
            2,
            0,
            0,
            0,
            3,
            0,
            0,
            0,
            .. "abc"u8,
            3,
            0,
            0,
            0,
            .. "a=b"u8,
        ];
        Assert.AreEqual(
            new KeyValuePair<string, string>("a", "b"),
            OggOpusTags.Parse(packet).Comments.Single()
        );
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("A=B")]
    [DataRow("Ä")]
    [DataRow("A\n")]
    public void Tags_InvalidName_IsRefused(string name) =>
        _ = Assert.ThrowsExactly<ArgumentException>(() =>
            new OggOpusTags("encoder", new KeyValuePair<string, string>(name, "value"))
        );

    private static OggOpusHeader RoundTrip(OggOpusHeader header) =>
        OggOpusHeader.Parse(Write(header));

    private static byte[] Write(OggOpusHeader header)
    {
        byte[] packet = new byte[header.Length];
        header.WriteTo(packet);
        return packet;
    }
}
