using System.Buffers;
using System.Globalization;
using LibOpus.Interop.Ogg;
using static LibOpus.Interop.Tests.Signals;

namespace LibOpus.Interop.Tests.Ogg;

[TestClass]
public sealed class OggOpusDecoderTests(TestContext context)
{
    [TestMethod]
    [DataRow(1, 48_000)]
    [DataRow(2, 48_000)]
    [DataRow(2, 24_000)]
    [DataRow(6, 48_000)]
    public async Task Read_GivesExactlyTheAudioWritten(int channels, int sampleRate)
    {
        float[] source = Chord(channels, frames: 100, sampleRate);
        int length = (source.Length / channels) - (sampleRate / 100);
        source = source[..(length * channels)];
        byte[] file = Encode(source, channels, sampleRate);

        await using OggOpusDecoder decoder = await OpenAsync(file, sampleRate);
        Assert.AreEqual(channels, decoder.Channels);
        Assert.AreEqual(sampleRate, decoder.SampleRate);
        Assert.AreEqual(
            length * (long)(Rate / sampleRate),
            await decoder.GetLengthAsync(context.CancellationToken)
        );
        float[] decoded = await ReadAllAsync(decoder);
        Assert.HasCount(source.Length, decoded);

        // Neither delay nor padding is left.
        int compared = channels >= 6 ? channels - 1 : channels;
        for (int c = 0; c < compared; c++)
        {
            Assert.IsGreaterThan(
                0.97,
                Correlation(Channel(source, c, channels), Channel(decoded, c, channels), 0, 1)
            );
        }
    }

    [TestMethod]
    public async Task Seek_GivesTheAudioThere()
    {
        float[] source = Noise(500);
        await using OggOpusDecoder decoder = await OpenAsync(Encode(source, 1, Rate));
        Assert.IsTrue(decoder.CanSeek);
        float[] whole = await ReadAllAsync(decoder);
        foreach (int target in new[] { 300_001, 0, 12_345, 479_000 })
        {
            await decoder.SeekAsync(target, context.CancellationToken);
            float[] rest = await ReadAllAsync(decoder);
            Assert.HasCount(whole.Length - target, rest);

            // The 80 ms decoded before bring the decoder close to where it is without the seek; noise from anywhere else
            // would differ by more than the noise itself.
            int compared = Math.Min(rest.Length, Rate / 10);
            float[] difference =
            [
                .. rest.Take(compared).Select((sample, i) => sample - whole[target + i]),
            ];
            Assert.IsLessThan(
                Rms(whole) / 4,
                Rms(difference),
                string.Create(CultureInfo.InvariantCulture, $"to {target}")
            );
        }
    }

    [TestMethod]
    public async Task Read_LostPage_IsConcealed_AndLastsAsLong()
    {
        float[] source = Tone(1, frames: 200);
        byte[] file = Encode(source, 1, Rate);
        (int offset, int length) = OggOpusReaderTests.Pages(file)[3];
        await using OggOpusDecoder decoder = await OpenAsync([
            .. file[..offset],
            .. file[(offset + length)..],
        ]);
        Assert.HasCount(source.Length, await ReadAllAsync(decoder));
    }

    [TestMethod]
    public async Task Read_PacketThatDoesNotDecode_IsConcealed()
    {
        // The table of contents promises two frames of equal length, and the rest has an odd one.
        byte[] corrupt = [0xF9, 1, 2, 3];
        byte[][] packets = Encoded(20);
        packets[10] = corrupt;
        await using OggOpusDecoder decoder = await OpenAsync(OggOpusReaderTests.Write(packets));
        Assert.HasCount((20 * Frame) - 312 + Frame, await ReadAllAsync(decoder));
    }

    [TestMethod]
    public async Task ChainedStreams_MayHaveOtherChannels()
    {
        byte[] file = [.. Encode(Chord(2, 50), 2, Rate), .. Encode(Tone(1, 30), 1, Rate)];
        await using OggOpusDecoder decoder = await OpenAsync(file);
        OpusPcmDecoder first = decoder.Decoder;
        Assert.HasCount(50 * Frame * 2, await ReadAllAsync(decoder));
        Assert.IsTrue(await decoder.MoveToNextStreamAsync(context.CancellationToken));
        Assert.AreNotSame(first, decoder.Decoder);
        Assert.AreEqual(1, decoder.Channels);
        Assert.HasCount(30 * Frame, await ReadAllAsync(decoder));
        Assert.IsFalse(await decoder.MoveToNextStreamAsync(context.CancellationToken));
        Assert.AreEqual(0, await decoder.ReadAsync(new float[Frame], context.CancellationToken));
    }

    [TestMethod]
    public async Task Read_AppliesTheHeadersGain()
    {
        float[] source = Tone(1, frames: 50);
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Audio);
        ArrayBufferWriter<byte> output = new();
        using (
            OggOpusWriter writer = new(
                output,
                new OggOpusHeader(OpusChannelMapping.Mono, encoder.Lookahead, 0, -6 * 256)
            )
        )
        {
            foreach (byte[] packet in EncodeAll(encoder, source))
            {
                writer.WritePacket(packet);
            }

            writer.Finish();
        }

        await using OggOpusDecoder decoder = await OpenAsync(output.WrittenSpan.ToArray());
        Assert.AreEqual(0.5, Rms(await ReadAllAsync(decoder)) / Rms(source), 0.02);
    }

    [TestMethod]
    public async Task Read_NotWholeFrames_IsRefused()
    {
        await using OggOpusDecoder decoder = await OpenAsync(Encode(Chord(2, 5), 2, Rate));
        _ = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            decoder.ReadAsync(new float[3], context.CancellationToken).AsTask()
        );
        _ = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            decoder.ReadAsync(default, context.CancellationToken).AsTask()
        );
        _ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            OpenAsync([], sampleRate: 44_100)
        );
    }

    private static byte[][] Encoded(int frames)
    {
        using OpusEncoder encoder = new(Rate, 1, OpusApplication.Audio);
        return EncodeAll(encoder, Tone(1, frames));
    }

    // Encodes audio of any length, with enough silence behind it that the encoder's delay cuts nothing off.
    private static byte[] Encode(float[] pcm, int channels, int sampleRate)
    {
        using OpusPcmEncoder encoder =
            channels <= 2
                ? new OpusEncoder(sampleRate, channels, OpusApplication.Audio)
                : new OpusMultistreamEncoder(
                    sampleRate,
                    OpusChannelMapping.Surround(channels),
                    OpusApplication.Audio
                );
        encoder.Bitrate = 128_000 * channels;
        int frame = sampleRate / 50 * channels;
        int frames = (pcm.Length + (encoder.Lookahead * channels) + frame - 1) / frame;
        float[] padded = new float[frames * frame];
        pcm.CopyTo(padded, 0);
        ArrayBufferWriter<byte> output = new();
        using OggOpusWriter writer = new(output, OggOpusHeader.For(encoder));
        for (int f = 0; f < frames; f++)
        {
            writer.Advance(
                encoder.Encode(
                    padded.AsSpan(f * frame, frame),
                    writer.GetPacketSpan(encoder.MaxPacketBytes)
                )
            );
        }

        writer.Finish(pcm.Length / channels * (long)(Rate / sampleRate));
        return output.WrittenSpan.ToArray();
    }

    private Task<OggOpusDecoder> OpenAsync(byte[] file, int sampleRate = Rate) =>
        OggOpusDecoder.OpenAsync(
            new MemoryStream(file),
            sampleRate,
            cancellationToken: context.CancellationToken
        );

    private async Task<float[]> ReadAllAsync(OggOpusDecoder decoder)
    {
        // A size of its own, so reads and packets do not line up.
        float[] buffer = new float[777 * decoder.Channels];
        List<float> pcm = [];
        while (await decoder.ReadAsync(buffer, context.CancellationToken) is var samples and > 0)
        {
            pcm.AddRange(buffer.AsSpan(0, samples * decoder.Channels));
        }

        return [.. pcm];
    }
}
