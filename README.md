# LibOpus.Interop

.NET bindings for [libopus](https://opus-codec.org/) 1.6, for .NET 11: encoding and decoding with every control typed,
recovery of lost packets, and reading and writing Ogg Opus files, over complete source-generated bindings to the
library. libopus ships in the package for Windows, Linux (glibc and musl) and macOS.

- **Mono and stereo, surround and ambisonics**, in float, 16-bit and 24-bit PCM at 8 to 48 kHz, and 96 kHz with the
  quality extension, in 2.5 to 120 ms frames.
- **Every control typed**: bitrate (changed between frames), complexity, variable or constant bitrate, in-band forward
  error correction and the loss it is tuned for, discontinuous transmission, signal type, bandwidth, prediction, gain.
- **Lost packets**: concealed, recovered from the next packet's forward error correction, or recovered by whole bursts
  from deep redundancy (DRED).
- **Neural speech features** of libopus: better concealment, enhancement of speech coded at low rates, and extension of
  its bandwidth.
- **Ogg Opus** (RFC 7845): writing, reading live or from a file, seeking, tags, chained streams, damaged files.
- **Packets**: inspecting, merging, splitting, padding.
- **A resampler** for 44.1 kHz and every other rate Opus does not code.
- **Allocation-free** encoding and decoding: spans in, counts out.
- **Native AOT**: libopus is linked into the executable.

## Getting started

```bash
dotnet add package LibOpus.Interop
```

```csharp
using LibOpus.Interop;

using OpusEncoder encoder = new(48_000, channels: 2, OpusApplication.Audio) { Bitrate = 96_000 };
using OpusDecoder decoder = new(48_000, channels: 2);

float[] pcm = new float[960 * 2]; // 20 ms, interleaved
byte[] packet = new byte[encoder.MaxPacketBytes];
int length = encoder.Encode(pcm, packet);

float[] decoded = new float[OpusPacket.MaxSamplesPerChannel * 2];
int samples = decoder.Decode(packet.AsSpan(0, length), decoded);
```

## Lost packets

Decoding an empty packet conceals a loss. An encoder with in-band forward error correction repeats the last packet's
speech in the next one, which recovers a single loss:

```csharp
encoder.InbandFec = OpusInbandFec.On;
encoder.PacketLossPercentage = 15;

int recovered = decoder.DecodeForwardErrorCorrection(nextPacket, decoded.AsSpan(0, 960 * 2));
```

Deep redundancy repeats up to a second in every packet at a very low rate, which recovers a burst. It needs the
weights of libopus's neural features, 5 MB in a package of their own:

```bash
dotnet add package LibOpus.Interop.Model
```

```csharp
using LibOpus.Interop.Model;

encoder.UseModel(OpusStandardModel.Shared);
encoder.DeepRedundancy = TimeSpan.FromMilliseconds(500);
encoder.PacketLossPercentage = 20; // its share of the bitrate

// Five packets of 20 ms were lost before this one.
decoder.UseModel(OpusStandardModel.Shared);
using OpusDeepRedundancyDecoder reader = new(OpusStandardModel.Shared);
using OpusDeepRedundancy redundancy = new();
if (reader.Read(packetAfterTheGap, redundancy, maxSamples: 5 * 960, sampleRate: 48_000))
{
    for (int lost = 5; lost > 0; lost--)
    {
        int offset = lost * 960; // how far before this packet
        if (offset <= redundancy.AvailableSamples)
        {
            decoder.DecodeDeepRedundancy(redundancy, offset, decoded.AsSpan(0, 960 * 2));
        }
        else
        {
            decoder.Decode([], decoded.AsSpan(0, 960 * 2));
        }
    }
}
```

The format of deep redundancy is not final: both sides need the same libopus version, and a decoder of another one skips
it.

With a model, a decoder also uses the neural features its `Complexity` asks for: concealment from 5, enhancement of
speech coded at low rates from 6, better from 7, and with `BandwidthExtension` a full band from speech coded at 8 kHz
bandwidth from 4.

### What they cost

The code of the neural features adds 170 to 220 KB to the library, and the weights are 5.4 MB. Nothing of it runs
before `UseModel`. The time for 20 ms of mono speech, in microseconds:

| | Windows, Ryzen 9 5900HX | Linux, Ryzen 7 6800U | macOS, Apple M4 |
| --- | ---: | ---: | ---: |
| Encode at 24 kbit/s | 151 | 145 | 114 |
| Encode with 500 ms of deep redundancy, at 40 kbit/s | 192 | 181 | 143 |
| Decode | 33 | 27 | 12 |
| Decode with enhancement (complexity 6) | 49 | 47 | 26 |
| Decode with better enhancement (complexity 7) | 100 | 101 | 75 |
| Decode with bandwidth extension (complexity 4) | 168 | 174 | 131 |
| Conceal a lost packet | 18 | 16 | 7 |
| Conceal a lost packet, neural (complexity 5) | 599 | 564 | 448 |
| Read deep redundancy, once per gap | 20 | 20 | 14 |
| Recover a packet from it | 120 | 141 | 103 |

Neural concealment costs the most: 3 % of a core, and only while packets are missing.
`dotnet run -c Release eng/measure-neural.cs` measures another machine.

## Surround and ambisonics

```csharp
OpusChannelMapping mapping = OpusChannelMapping.Surround(6); // 5.1 in Vorbis order
using OpusMultistreamEncoder encoder = new(48_000, mapping, OpusApplication.Audio);
using OpusMultistreamDecoder decoder = new(48_000, mapping);
```

`OpusChannelMapping` also has ambisonics with a stream for each channel, discrete channels, and mappings of your own.
`OpusProjectionEncoder` mixes ambisonics into fewer streams. They share the controls and methods of `OpusEncoder`
through `OpusPcmEncoder`, and `GetStream` reaches the encoder of one stream.

## Ogg Opus

```csharp
using LibOpus.Interop.Ogg;

await using OggOpusDecoder file = await OggOpusDecoder.OpenAsync(File.OpenRead("speech.opus"));
Console.WriteLine(file.Tags.GetValues("TITLE").FirstOrDefault());
await file.SeekAsync(30 * OggOpus.SampleRate);

float[] pcm = new float[4800 * file.Channels];
while (await file.ReadAsync(pcm) is var samples and > 0)
{
    // samples * file.Channels floats
}
```

`OggOpusReader` gives the packets instead of the audio, with their positions. `OggOpusWriter` writes into an
`IBufferWriter<byte>`; packets are encoded straight into the page:

```csharp
using OggOpusWriter writer = new(output, OggOpusHeader.For(encoder));
writer.Advance(encoder.Encode(pcm, writer.GetPacketSpan(encoder.MaxPacketBytes)));
writer.Finish(sampleCount);
```

The encoder delays the audio by its `Lookahead`. Encode that much silence after the end, so that the last samples come
out, and give `Finish` the real length. [samples/Convert](samples/Convert/Program.cs) converts WAV to Ogg Opus and back.

## Other sample rates

```csharp
OpusResampler resampler = new(44_100, 48_000, channels: 2);
int samples = resampler.Resample(input, output);
```

It takes a stream in pieces of any size. Aliases and images beyond the edge of the band are at least 90 dB down.

## Native AOT

`PublishAot` links libopus into the executable, for one file to deploy. `LibOpusStaticLink=false` keeps the shared
library beside it.

| Runtime | |
| --- | --- |
| `win-x64`, `win-arm64` | |
| `linux-x64`, `linux-arm64` | glibc 2.28 or later |
| `linux-musl-x64`, `linux-musl-arm64` | Alpine |
| `linux-arm` | glibc 2.35 or later; tested under emulation, not on a board |
| `osx-x64`, `osx-arm64` | macOS 12 or later |

## The bindings

libopus's own functions are in `LibOpus.Interop.Native` under their own names (`Opus.opus_encode`,
`Opus.OPUS_SET_BITRATE_REQUEST`). The controls go through `Opus.opus_interop_*_ctl*`, which are fixed-signature forms of
libopus's variadic ones.

## Building

See [CONTRIBUTING.md](CONTRIBUTING.md): `cmake -P eng/build-native.cmake` builds libopus from the pinned source, then
`dotnet build` and `dotnet test`. [CHANGELOG.md](CHANGELOG.md) lists what changed.

## License

MIT for this library. libopus is BSD-3-Clause; its license ships in the package as `LICENSE.opus.txt`.
