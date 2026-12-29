namespace LibOpus.Interop.Ogg;

/// <summary>What every Ogg Opus stream has in common (RFC 7845).</summary>
public static class OggOpus
{
    /// <summary>The rate of granule positions, pre-skip and every sample count here, whatever the audio's own rate.</summary>
    public const int SampleRate = 48_000;

    /// <summary>The media type of a file, with its codec.</summary>
    public const string MediaType = "audio/ogg; codecs=opus";
}
