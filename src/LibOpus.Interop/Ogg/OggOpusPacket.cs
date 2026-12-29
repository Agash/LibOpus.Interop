namespace LibOpus.Interop.Ogg;

/// <summary>A packet of an Ogg Opus stream, with what of its audio is to be heard.</summary>
/// <param name="Data">The packet, valid until the next one is read.</param>
/// <param name="Position">
/// Where its audio starts, in samples per channel at 48 kHz from the start of what is heard. The first packets are before
/// it, by the pre-skip.
/// </param>
/// <param name="Duration">The samples per channel at 48 kHz it decodes to.</param>
/// <param name="SkipStart">How many of them to drop from the start: the pre-skip, or what lies before a sought position.</param>
/// <param name="SkipEnd">How many of them to drop from the end, which is the encoder's padding.</param>
/// <param name="LostSamples">The samples per channel at 48 kHz missing before it, from pages lost or damaged.</param>
public readonly record struct OggOpusPacket(
    ReadOnlyMemory<byte> Data,
    long Position,
    int Duration,
    int SkipStart,
    int SkipEnd,
    long LostSamples
);
