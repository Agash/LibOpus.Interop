# Changelog

## Unreleased

### What to change

| Before | Now |
| --- | --- |
| `new OggOpusWriter(output, channels, inputSampleRate, preSkip)` | `new OggOpusWriter(output, OggOpusHeader.For(encoder, inputSampleRate))` |
| `OggOpusWriter.Finish(sampleCount48k:)` | `Finish(sampleCount:)` |
| `using LibOpus.Interop;` for the Ogg types | `using LibOpus.Interop.Ogg;` |
| `Decode([], pcm)` for a lost packet | `ConcealLoss(pcm)`, for gaps of any length; an empty packet is refused as damaged |
| A packet buffer of `OpusPacket.MaxFrameBytes` | `encoder.MaxPacketBytes`, which also holds packets of several frames |

Code that takes any encoder or decoder can take `OpusPcmEncoder` or `OpusPcmDecoder`, the bases of all of them.

### Added

- `OpusMultistreamEncoder` and `OpusMultistreamDecoder` for surround sound, ambisonics and discrete channels, laid out
  by `OpusChannelMapping`, and `OpusProjectionEncoder` and `OpusProjectionDecoder` for ambisonics mixed into fewer
  streams.
- Deep redundancy (DRED): `OpusEncoder.DeepRedundancy`, `OpusDeepRedundancyDecoder` and
  `OpusDecoder.DecodeDeepRedundancy` recover bursts of lost packets.
- `UseModel` gives encoders and decoders the weights of libopus's neural features. They come in the new package
  `LibOpus.Interop.Model` or from a file.
- `OpusDecoder.BandwidthExtension`, `OpusPcmDecoder.Complexity`, `OpusPcmEncoder.QualityExtension` and audio at 96 kHz.
- `OpusRepacketizer` merges and splits packets. `OpusPacket.GetFrames`, `Pad` and `Unpad`, and `OpusSoftClipper`.
- `OggOpusReader` and `OggOpusDecoder` read Ogg Opus, with seeking, chained streams and damage. `OggOpusWriter` writes
  every channel layout, tags, packets of any size, and with `Flush` what waits for a fuller page.
- `OpusResampler` for input at 44.1 kHz and other rates Opus does not code.
- Native AOT programs have libopus linked into the executable.
- `eng/measure-neural.cs` measures what the neural features cost; the README has the numbers of three machines.
- Libraries for `linux-musl-x64`, `linux-musl-arm64` and `linux-arm`.

### Fixed

- The granule positions of an Ogg Opus file counted the pre-skip on top of the packets' samples. A stream could end up
  to the encoder's lookahead earlier than its last position said.
- The library for `osx-x64` was built without its SSE and AVX code.
