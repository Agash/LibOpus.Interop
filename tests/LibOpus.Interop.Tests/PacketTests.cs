using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests;

[TestClass]
public sealed class PacketTests
{
    [TestMethod]
    public void GetFrames_OfAMergedPacket_FindsEachFrame()
    {
        byte[][] packets = Encode(3);
        byte[] merged = Merge(packets);
        var frames = new Range[OpusPacket.MaxFrames];
        Assert.AreEqual(3, OpusPacket.GetFrames(merged, frames));
        for (int f = 0; f < 3; f++)
        {
            // A packet of one frame is the table of contents and the frame.
            Assert.AreSequenceEqual(packets[f][1..], merged[frames[f]]);
        }

        OpusException tooFew = Assert.ThrowsExactly<OpusException>(() =>
            OpusPacket.GetFrames(merged, new Range[2])
        );
        Assert.AreEqual(OpusError.BufferTooSmall, tooFew.Error);
        _ = Assert.ThrowsExactly<OpusException>(() => OpusPacket.GetFrames([], frames));
    }

    [TestMethod]
    public void Pad_ThenUnpad_GivesThePacketBack()
    {
        byte[] packet = Encode(1)[0];
        byte[] buffer = new byte[packet.Length + 300];
        packet.CopyTo(buffer, 0);
        OpusPacket.Pad(buffer, packet.Length);
        using OpusDecoder decoder = new(Rate, 1);
        Assert.AreEqual(Frame, decoder.Decode(buffer, new float[Frame]));
        int length = OpusPacket.Unpad(buffer);
        Assert.AreSequenceEqual(packet, buffer[..length]);
    }

    [TestMethod]
    public void Pad_MultistreamPacket_ThenUnpad_GivesThePacketBack()
    {
        using OpusMultistreamEncoder encoder = new(
            Rate,
            OpusChannelMapping.Surround(6),
            OpusApplication.Audio
        );
        byte[] packet = EncodeAll(encoder, Chord(6, frames: 1))[0];
        byte[] buffer = new byte[packet.Length + 40];
        packet.CopyTo(buffer, 0);
        OpusPacket.Pad(buffer, packet.Length, encoder.Mapping.StreamCount);
        using OpusMultistreamDecoder decoder = new(Rate, encoder.Mapping);
        Assert.AreEqual(Frame, decoder.Decode(buffer, new float[Frame * 6]));
        Assert.AreEqual(packet.Length, OpusPacket.Unpad(buffer, encoder.Mapping.StreamCount));
    }

    [TestMethod]
    public void Pad_BeyondTheBuffer_IsRefused()
    {
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OpusPacket.Pad(new byte[4], 5));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OpusPacket.Pad(new byte[4], 0));
        _ = Assert.ThrowsExactly<OpusException>(() => OpusPacket.Unpad([]));
    }

    [TestMethod]
    public void Repacketizer_MergesPackets_ThatDecodeAlike()
    {
        byte[][] packets = Encode(3);
        byte[] merged = Merge(packets);
        Assert.AreEqual(3 * Frame, OpusPacket.GetSampleCount(merged, Rate));
        using OpusDecoder one = new(Rate, 1);
        using OpusDecoder other = new(Rate, 1);
        float[] together = new float[3 * Frame];
        Assert.AreEqual(3 * Frame, one.Decode(merged, together));
        Assert.AreSequenceEqual(DecodeAll(other, packets), together);
    }

    [TestMethod]
    public void Repacketizer_SplitsAPacket_IntoTheOnesItWasMadeOf()
    {
        byte[][] packets = Encode(3);
        using OpusRepacketizer repacketizer = new();
        Assert.IsTrue(repacketizer.TryAdd(Merge(packets)));
        Assert.AreEqual(3, repacketizer.FrameCount);
        byte[] packet = new byte[OpusPacket.MaxFrameBytes];
        for (int f = 0; f < 3; f++)
        {
            Assert.AreSequenceEqual(packets[f], packet[..repacketizer.Write(f, 1, packet)]);
        }

        _ = Assert.ThrowsExactly<OpusException>(() => repacketizer.Write(2, 2, packet));
        repacketizer.Clear();
        Assert.AreEqual(0, repacketizer.FrameCount);
        _ = Assert.ThrowsExactly<OpusException>(() => repacketizer.Write(packet));
    }

    [TestMethod]
    public void Repacketizer_PacketThatDoesNotFit_IsLeftOut()
    {
        byte[] mono = Encode(1)[0];
        using OpusEncoder encoder = new(Rate, 2, OpusApplication.Audio) { ForceChannels = 2 };
        byte[] stereo = EncodeAll(encoder, Chord(2, frames: 1))[0];
        using OpusRepacketizer repacketizer = new();
        Assert.IsTrue(repacketizer.TryAdd(mono));
        Assert.IsFalse(repacketizer.TryAdd(stereo));
        Assert.IsFalse(repacketizer.TryAdd(default));
        Assert.AreEqual(1, repacketizer.FrameCount);

        // 120 ms are six frames of 20 ms.
        for (int f = 1; f < 6; f++)
        {
            Assert.IsTrue(repacketizer.TryAdd(mono));
        }

        Assert.IsFalse(repacketizer.TryAdd(mono));
        Assert.AreEqual(6, repacketizer.FrameCount);
    }

    [TestMethod]
    public void SoftClipper_BringsSamplesIntoRange_AndLeavesTheRest()
    {
        OpusSoftClipper clipper = new(channels: 2);
        float[] pcm = new float[Frame * 2];
        for (int i = 0; i < Frame; i++)
        {
            pcm[i * 2] = (float)(1.8 * Math.Sin(i * 0.05));
            pcm[(i * 2) + 1] = (float)(0.5 * Math.Sin(i * 0.05));
        }

        float[] quiet = Channel(pcm, 1, 2);
        clipper.Clip(pcm);
        Assert.IsTrue(pcm.All(static s => s is >= -1 and <= 1));
        Assert.AreSequenceEqual(quiet, Channel(pcm, 1, 2));
        _ = Assert.ThrowsExactly<ArgumentException>(() => clipper.Clip(new float[3]));
        _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OpusSoftClipper(0));
    }

    private static byte[][] Encode(int frames)
    {
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Audio) { Bitrate = 64_000 };
        return EncodeAll(encoder, Tone(1, frames));
    }

    private static byte[] Merge(byte[][] packets)
    {
        using OpusRepacketizer repacketizer = new();
        foreach (byte[] packet in packets)
        {
            Assert.IsTrue(repacketizer.TryAdd(packet));
        }

        byte[] merged = new byte[packets.Sum(static p => p.Length + 2)];
        return merged[..repacketizer.Write(merged)];
    }
}
