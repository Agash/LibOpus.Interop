using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>What an encoder is tuned for, chosen when it is created (<c>OPUS_APPLICATION_*</c>).</summary>
public enum OpusApplication
{
    /// <summary>Speech intelligibility first: voice calls and conferencing.</summary>
    Voip = OPUS_APPLICATION_VOIP,

    /// <summary>Faithful reproduction of the input: music, mixed content, streaming.</summary>
    Audio = OPUS_APPLICATION_AUDIO,

    /// <summary>The lowest delay, with the speech-only modes left out.</summary>
    RestrictedLowDelay = OPUS_APPLICATION_RESTRICTED_LOWDELAY,

    /// <summary>The SILK modes only (libopus 1.6).</summary>
    RestrictedSilk = OPUS_APPLICATION_RESTRICTED_SILK,

    /// <summary>The CELT modes only (libopus 1.6).</summary>
    RestrictedCelt = OPUS_APPLICATION_RESTRICTED_CELT,
}
