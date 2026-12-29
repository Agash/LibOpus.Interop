using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>A frame duration the encoder may be held to (<c>OPUS_FRAMESIZE_*</c>).</summary>
public enum OpusFrameDuration
{
    /// <summary>The duration of the PCM handed to each encode (the default).</summary>
    FromInput = OPUS_FRAMESIZE_ARG,

    /// <summary>2.5 ms.</summary>
    Ms2_5 = OPUS_FRAMESIZE_2_5_MS,

    /// <summary>5 ms.</summary>
    Ms5 = OPUS_FRAMESIZE_5_MS,

    /// <summary>10 ms.</summary>
    Ms10 = OPUS_FRAMESIZE_10_MS,

    /// <summary>20 ms.</summary>
    Ms20 = OPUS_FRAMESIZE_20_MS,

    /// <summary>40 ms.</summary>
    Ms40 = OPUS_FRAMESIZE_40_MS,

    /// <summary>60 ms.</summary>
    Ms60 = OPUS_FRAMESIZE_60_MS,

    /// <summary>80 ms.</summary>
    Ms80 = OPUS_FRAMESIZE_80_MS,

    /// <summary>100 ms.</summary>
    Ms100 = OPUS_FRAMESIZE_100_MS,

    /// <summary>120 ms.</summary>
    Ms120 = OPUS_FRAMESIZE_120_MS,
}
