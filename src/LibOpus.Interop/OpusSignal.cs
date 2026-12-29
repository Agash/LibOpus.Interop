using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>What the encoder is told the input is (<c>OPUS_SIGNAL_*</c>).</summary>
public enum OpusSignal
{
    /// <summary>The encoder decides from the input.</summary>
    Auto = OPUS_AUTO,

    /// <summary>Speech.</summary>
    Voice = OPUS_SIGNAL_VOICE,

    /// <summary>Music.</summary>
    Music = OPUS_SIGNAL_MUSIC,
}
