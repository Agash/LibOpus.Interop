using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>An audio bandpass (<c>OPUS_BANDWIDTH_*</c>).</summary>
public enum OpusBandwidth
{
    /// <summary>The encoder decides.</summary>
    Auto = OPUS_AUTO,

    /// <summary>4 kHz.</summary>
    Narrowband = OPUS_BANDWIDTH_NARROWBAND,

    /// <summary>6 kHz.</summary>
    Mediumband = OPUS_BANDWIDTH_MEDIUMBAND,

    /// <summary>8 kHz.</summary>
    Wideband = OPUS_BANDWIDTH_WIDEBAND,

    /// <summary>12 kHz.</summary>
    SuperWideband = OPUS_BANDWIDTH_SUPERWIDEBAND,

    /// <summary>20 kHz.</summary>
    Fullband = OPUS_BANDWIDTH_FULLBAND,
}
