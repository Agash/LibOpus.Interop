using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using LibOpus.Interop.Ogg;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests.Ogg;

[TestClass]
public sealed class OggOpusReaderTests(TestContext context)
{
    private const int LargePacket = 70_000;

    [TestMethod]
    public async Task Read_GivesThePacketsWritten_WhateverTheSizeOfTheReads()
    {
        byte[][] packets = Packets(400);
        packets[7] = Large(1);
        packets[8] = Large(2);
        byte[] file = Write(packets, sampleCount: (400 * Frame) - 412);
        foreach (int chunk in new[] { 1, 37, 5000, int.MaxValue })
        {
            await using OggOpusReader reader = await OggOpusReader.OpenAsync(
                new ChunkedStream(file, chunk, canSeek: false),
                cancellationToken: context.CancellationToken
            );
            Assert.AreEqual("LibOpus.Interop.Tests", reader.Tags.Vendor);
            Assert.IsFalse(reader.CanSeek);
            (List<byte[]> read, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
            Assert.HasCount(400, read);
            for (int i = 0; i < 400; i++)
            {
                Assert.AreSequenceEqual(packets[i], read[i]);
                Assert.AreEqual((i * Frame) - 312, placed[i].Position);
                Assert.AreEqual(0, placed[i].LostSamples);
            }

            Assert.AreEqual(312, placed[0].SkipStart);
            Assert.AreEqual(0, placed[1].SkipStart);
            Assert.AreEqual(
                100,
                placed[^1].SkipEnd,
                "412 samples fewer than the packets hold, 312 of them the pre-skip"
            );
            Assert.IsFalse(await reader.ReadAsync(context.CancellationToken));
        }
    }

    [TestMethod]
    public async Task Read_LostPage_TellsWhatIsMissing()
    {
        byte[][] packets = Packets(400);
        byte[] file = Write(packets);
        List<(int Offset, int Length)> pages = Pages(file);
        (int offset, int length) = pages[4];
        byte[] damaged = [.. file];
        damaged[offset + length - 1] ^= 0xFF;
        foreach (
            byte[] broken in new[] { damaged, [.. file[..offset], .. file[(offset + length)..]] }
        )
        {
            await using OggOpusReader reader = await OpenAsync(broken);
            (List<byte[]> read, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
            int lost = file.AsSpan(offset + 27, file[offset + 26])
                .ToArray()
                .Count(static l => l < 255);
            Assert.HasCount(400 - lost, read);
            OggOpusPacket after = placed.Single(static p => p.LostSamples > 0);
            Assert.AreEqual(lost * Frame, after.LostSamples);
            Assert.AreEqual((399 * Frame) - 312, placed[^1].Position);
            Assert.IsTrue(
                placed
                    .Zip(placed.Skip(1))
                    .All(static p =>
                        p.Second.Position - p.Second.LostSamples == p.First.Position + Frame
                    )
            );
        }
    }

    [TestMethod]
    public async Task Read_JunkBetweenPages_IsPassedOver()
    {
        byte[][] packets = Packets(300);
        byte[] file = Write(packets);
        List<byte> spread = [.. "OggSOggOgg not a page"u8];
        foreach ((int offset, int length) in Pages(file))
        {
            spread.AddRange(file.AsSpan(offset, length));
            spread.AddRange("Ogg OggS\0\0"u8);
        }

        await using OggOpusReader reader = await OpenAsync([.. spread]);
        (List<byte[]> read, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
        Assert.HasCount(300, read);
        Assert.AreEqual(0, placed.Sum(static p => p.LostSamples));
    }

    [TestMethod]
    public async Task Read_CutShort_GivesWhatIsThere()
    {
        byte[] file = Write(Packets(300));
        int lastPage = Pages(file)[^1].Offset;
        await using OggOpusReader reader = await OpenAsync(file[..(lastPage + 100)]);
        (List<byte[]> read, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
        Assert.IsGreaterThan(200, read.Count);
        Assert.IsLessThan(300, read.Count);
        Assert.AreEqual(0, placed[^1].SkipEnd);
    }

    [TestMethod]
    public async Task Read_AnotherStreamInBetween_IsPassedOver()
    {
        byte[][] packets = Packets(200);
        byte[] file = Write(packets);
        byte[] other = Write(Packets(200), serial: 99);
        List<byte> mixed = [];
        List<(int Offset, int Length)> theirs = Pages(other);
        List<(int Offset, int Length)> ours = Pages(file);
        for (int i = 0; i < ours.Count; i++)
        {
            mixed.AddRange(file.AsSpan(ours[i].Offset, ours[i].Length));
            mixed.AddRange(other.AsSpan(theirs[i].Offset, theirs[i].Length));
        }

        await using OggOpusReader reader = await OpenAsync([.. mixed]);
        (List<byte[]> read, _) = await ReadAllAsync(reader);
        Assert.HasCount(200, read);
    }

    [TestMethod]
    public async Task ChainedStreams_AreReadOneAfterTheOther()
    {
        byte[] file =
        [
            .. Write(Packets(60), serial: 1),
            .. Write(Packets(80), serial: 2, mapping: OpusChannelMapping.Stereo),
            .. Write([], serial: 3),
            .. Write(Packets(5), serial: 4),
        ];
        await using OggOpusReader reader = await OpenAsync(file);
        List<int> counts = [];
        List<int> channels = [];
        do
        {
            channels.Add(reader.Header.Mapping.Channels);
            (List<byte[]> read, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
            counts.Add(read.Count);
            Assert.IsTrue(placed.Count == 0 || placed[0].Position == -312);
        } while (await reader.MoveToNextStreamAsync(context.CancellationToken));

        Assert.AreSequenceEqual([60, 80, 0, 5], counts);
        Assert.AreSequenceEqual([1, 2, 1, 1], channels);
        Assert.IsFalse(await reader.ReadAsync(context.CancellationToken));
    }

    [TestMethod]
    public async Task MoveToNextStream_WithoutReadingTheFirst_SkipsIt()
    {
        await using OggOpusReader reader = await OpenAsync([
            .. Write(Packets(300)),
            .. Write(Packets(7), serial: 5),
        ]);
        Assert.IsTrue(await reader.MoveToNextStreamAsync(context.CancellationToken));
        (List<byte[]> read, _) = await ReadAllAsync(reader);
        Assert.HasCount(7, read);
    }

    [TestMethod]
    public async Task Read_StreamJoinedLate_StartsAtZero()
    {
        // The pages of a live stream as someone receives them who joins after an hour (RFC 7845 section 4.5).
        byte[] file = Write(Packets(200));
        foreach ((int offset, int length) in Pages(file).Skip(2))
        {
            Span<byte> page = file.AsSpan(offset, length);
            BinaryPrimitives.WriteInt64LittleEndian(
                page[6..],
                BinaryPrimitives.ReadInt64LittleEndian(page[6..]) + (3600L * Rate)
            );
            Sign(page);
        }

        await using OggOpusReader reader = await OpenAsync(file);
        Assert.AreEqual(
            (200 * Frame) - 312,
            await reader.GetLengthAsync(context.CancellationToken)
        );
        (_, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
        Assert.AreEqual(-312, placed[0].Position);
        Assert.AreEqual(312, placed[0].SkipStart);
        Assert.AreEqual(0, placed.Sum(static p => p.LostSamples));
    }

    [TestMethod]
    public async Task Seek_GivesThePacketsFrom80MsBefore()
    {
        byte[][] packets = Packets(6000);
        packets[3000] = Large(3);
        byte[] file = Write(packets, sampleCount: (6000 * Frame) - 500);
        await using OggOpusReader reader = await OpenAsync(file);
        Assert.IsTrue(reader.CanSeek);
        long total = await reader.GetLengthAsync(context.CancellationToken);
        Assert.AreEqual((6000 * Frame) - 500, total);
        Assert.IsTrue(
            await reader.ReadAsync(context.CancellationToken),
            "asking for the length moves nothing"
        );
        Assert.AreEqual(-312, reader.Current.Position);

        foreach (
            long target in new[]
            {
                0,
                1,
                5000,
                (2999L * Frame) + 7,
                (3001L * Frame) + 900,
                4_000_000,
                total - 1,
                12_345,
            }
        )
        {
            await reader.SeekAsync(target, context.CancellationToken);
            Assert.IsTrue(await reader.ReadAsync(context.CancellationToken));
            OggOpusPacket first = reader.Current;
            Assert.IsLessThanOrEqualTo(
                Math.Max(-312, target - 3840),
                first.Position,
                string.Create(CultureInfo.InvariantCulture, $"to {target}")
            );
            Assert.IsGreaterThan(
                target - 3840 - Frame,
                first.Position + (target < 3840 ? 4000 : 0),
                string.Create(CultureInfo.InvariantCulture, $"to {target}")
            );
            Assert.AreEqual(0, first.LostSamples);
            OggOpusPacket packet = first;
            while (packet.SkipStart == packet.Duration)
            {
                Assert.IsTrue(await reader.ReadAsync(context.CancellationToken));
                packet = reader.Current;
            }

            Assert.AreEqual(target, packet.Position + packet.SkipStart);
            int index = (int)((packet.Position + 312) / Frame);
            Assert.AreSequenceEqual(packets[index], packet.Data.ToArray());
        }

        await reader.SeekAsync(total + 1000, context.CancellationToken);
        (_, List<OggOpusPacket> rest) = await ReadAllAsync(reader);
        Assert.IsTrue(
            rest.TrueForAll(static p => p.SkipStart == p.Duration),
            "nothing is heard after the end"
        );
    }

    [TestMethod]
    public async Task Seek_NotSeekable_IsRefused()
    {
        await using OggOpusReader reader = await OggOpusReader.OpenAsync(
            new ChunkedStream(Write(Packets(10)), 100, canSeek: false),
            cancellationToken: context.CancellationToken
        );
        _ = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            reader.SeekAsync(0, context.CancellationToken)
        );
        _ = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            reader.GetLengthAsync(context.CancellationToken)
        );
    }

    [TestMethod]
    public async Task Open_NoOpusStream_IsRefused_AndClosesTheStream()
    {
        MemoryStream empty = new([1, 2, 3]);
        _ = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            OggOpusReader.OpenAsync(empty, cancellationToken: context.CancellationToken)
        );
        Assert.IsFalse(empty.CanRead);
        byte[] file = Write(Packets(10));
        MemoryStream headerOnly = new(file[..Pages(file)[1].Offset]);
        _ = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            OggOpusReader.OpenAsync(headerOnly, leaveOpen: true, context.CancellationToken)
        );
        Assert.IsTrue(headerOnly.CanRead);
    }

    [TestMethod]
    public async Task Open_TagsLargerThanAPage_AreRead()
    {
        string cover = new('x', 200_000);
        ArrayBufferWriter<byte> output = new();
        using (
            OggOpusWriter writer = new(
                output,
                new OggOpusHeader(OpusChannelMapping.Mono, 312),
                new OggOpusTags(
                    "v",
                    new KeyValuePair<string, string>("METADATA_BLOCK_PICTURE", cover)
                )
            )
        )
        {
            writer.WritePacket(Packets(1)[0]);
            writer.Finish();
        }

        await using OggOpusReader reader = await OpenAsync(output.WrittenSpan.ToArray());
        Assert.AreEqual(cover, reader.Tags.GetValues("metadata_block_picture").Single());
        Assert.HasCount(1, (await ReadAllAsync(reader)).Data);
    }

    [TestMethod]
    public async Task Read_RandomDamage_NeverFails()
    {
        byte[] file = Write(Packets(300));
        int audio = Pages(file)[2].Offset;
        Random random = new(11);
        for (int round = 0; round < 200; round++)
        {
            byte[] damaged = [.. file];
            for (int i = 0; i < 20; i++)
            {
                damaged[random.Next(audio, damaged.Length)] = (byte)random.Next(256);
            }

            await using OggOpusReader reader = await OpenAsync(
                damaged[..random.Next(audio, damaged.Length)]
            );
            (_, List<OggOpusPacket> placed) = await ReadAllAsync(reader);
            Assert.IsTrue(
                placed
                    .Zip(placed.Skip(1))
                    .All(static p => p.Second.Position >= p.First.Position + p.First.Duration)
            );
        }
    }

    internal static byte[] Write(
        byte[][] packets,
        long? sampleCount = null,
        uint serial = 1,
        OpusChannelMapping? mapping = null
    )
    {
        ArrayBufferWriter<byte> output = new();
        using OggOpusWriter writer = new(
            output,
            new OggOpusHeader(mapping ?? OpusChannelMapping.Mono, 312),
            new OggOpusTags("LibOpus.Interop.Tests"),
            serial
        );
        foreach (byte[] packet in packets)
        {
            writer.WritePacket(packet);
        }

        writer.Finish(sampleCount);
        return output.WrittenSpan.ToArray();
    }

    internal static List<(int Offset, int Length)> Pages(byte[] file)
    {
        List<(int, int)> pages = [];
        for (int offset = 0; offset < file.Length; )
        {
            int length = OggPage.Measure(file.AsSpan(offset));
            pages.Add((offset, length));
            offset += length;
        }

        return pages;
    }

    // Packets of one 20 ms frame with content to tell them apart by.
    private static byte[][] Packets(int count) =>
        [
            .. Enumerable
                .Range(0, count)
                .Select(static i =>
                {
                    byte[] packet = new byte[40 + (i * 7 % 400)];
                    packet.AsSpan().Fill((byte)i);
                    packet[0] = 0xF8;
                    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1), i);
                    return packet;
                }),
        ];

    private static byte[] Large(byte content)
    {
        byte[] packet = new byte[LargePacket];
        packet.AsSpan().Fill(content);
        packet[0] = 0xF8;
        return packet;
    }

    private static void Sign(Span<byte> page)
    {
        page.Slice(22, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], OggCrc.Append(0, page));
    }

    private Task<OggOpusReader> OpenAsync(byte[] file) =>
        OggOpusReader.OpenAsync(
            new MemoryStream(file),
            cancellationToken: context.CancellationToken
        );

    private async Task<(List<byte[]> Data, List<OggOpusPacket> Placed)> ReadAllAsync(
        OggOpusReader reader
    )
    {
        List<byte[]> data = [];
        List<OggOpusPacket> placed = [];
        while (await reader.ReadAsync(context.CancellationToken))
        {
            data.Add(reader.Current.Data.ToArray());
            placed.Add(reader.Current);
        }

        return (data, placed);
    }
}
