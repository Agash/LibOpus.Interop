#pragma warning disable CA1506 // The sample shows the whole flow in one place.
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics.Tensors;
using Convert;
using LibOpus.Interop;
using LibOpus.Interop.Ogg;

// Converts between WAV and Ogg Opus: "Convert speech.wav speech.opus", or the other way around.
if (args is not [string input, string output])
{
    await Console.Error.WriteLineAsync(
        "Convert <input.wav> <output.opus>, or Convert <input.opus> <output.wav>"
    );
    return 2;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};
await (
    Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase)
        ? EncodeAsync(input, output, stop.Token)
        : DecodeAsync(input, output, stop.Token)
);
return 0;

static async Task EncodeAsync(string input, string output, CancellationToken cancellationToken)
{
    (float[] pcm, int sampleRate, int channels) = await WavFile.ReadAsync(input, cancellationToken);

    // Opus codes at 48 kHz and a few lower rates, so 44.1 kHz and the like are converted.
    OpusResampler resampler = new(sampleRate, OggOpus.SampleRate, channels);
    float[] resampled = new float[
        (resampler.GetMaxOutput(pcm.Length / channels) + resampler.GetMaxOutput(0)) * channels
    ];
    int samples = resampler.Resample(pcm, resampled);
    samples += resampler.Flush(resampled.AsSpan(samples * channels));

    using OpusPcmEncoder encoder =
        channels <= 2
            ? new OpusEncoder(OggOpus.SampleRate, channels, OpusApplication.Audio)
            : new OpusMultistreamEncoder(
                OggOpus.SampleRate,
                OpusChannelMapping.Surround(channels),
                OpusApplication.Audio
            );
    ArrayBufferWriter<byte> pages = new();
    OggOpusTags tags = new(
        OpusLibrary.Version,
        new KeyValuePair<string, string>("ENCODER", "LibOpus.Interop")
    );
    using OggOpusWriter writer = new(pages, OggOpusHeader.For(encoder, sampleRate), tags);
    await using FileStream file = File.Create(output);

    // The encoder delays the audio, so it gets that much silence after the end to push the last samples out.
    const int Frame = OggOpus.SampleRate / 50;
    float[] pcmFrame = new float[Frame * channels];
    for (int start = 0; start < samples + encoder.Lookahead; start += Frame)
    {
        ReadOnlySpan<float> rest = resampled.AsSpan(0, samples * channels);
        rest = rest[Math.Min(rest.Length, start * channels)..];
        rest = rest[..Math.Min(rest.Length, pcmFrame.Length)];
        pcmFrame.AsSpan().Clear();
        rest.CopyTo(pcmFrame);
        writer.Advance(encoder.Encode(pcmFrame, writer.GetPacketSpan(encoder.MaxPacketBytes)));
        await file.WriteAsync(pages.WrittenMemory, cancellationToken);
        pages.ResetWrittenCount();
    }

    writer.Finish(samples);
    await file.WriteAsync(pages.WrittenMemory, cancellationToken);
}

static async Task DecodeAsync(string input, string output, CancellationToken cancellationToken)
{
    await using OggOpusDecoder decoder = await OggOpusDecoder.OpenAsync(
        File.OpenRead(input),
        cancellationToken: cancellationToken
    );
    foreach ((string name, string value) in decoder.Tags.Comments)
    {
        Console.WriteLine($"{name}: {value}");
    }

    int channels = decoder.Channels;
    long length = await decoder.GetLengthAsync(cancellationToken);
    await using FileStream file = File.Create(output);
    await file.WriteAsync(
        WavFile.CreateHeader(decoder.SampleRate, channels, length * channels * 2),
        cancellationToken
    );
    float[] pcm = new float[decoder.SampleRate / 10 * channels];
    short[] integers = new short[pcm.Length];
    byte[] bytes = new byte[pcm.Length * 2];
    while (await decoder.ReadAsync(pcm, cancellationToken) is var samples and > 0)
    {
        Span<float> decoded = pcm.AsSpan(0, samples * channels);
        TensorPrimitives.Multiply(decoded, 32768f, decoded);
        TensorPrimitives.Round(decoded, decoded);
        TensorPrimitives.ConvertSaturating(decoded, integers.AsSpan(0, decoded.Length));
        for (int i = 0; i < decoded.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), integers[i]);
        }

        await file.WriteAsync(bytes.AsMemory(0, decoded.Length * 2), cancellationToken);
    }
}
