namespace LibOpus.Interop;

// The rates and channel counts libopus codes; checked here so the message names the argument.
internal static class OpusFormat
{
    public static void Check(int sampleRate)
    {
        if (sampleRate is not (8000 or 12000 or 16000 or 24000 or 48000 or 96000))
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleRate),
                sampleRate,
                "Opus codes at 8000, 12000, 16000, 24000, 48000 or 96000 Hz."
            );
        }
    }

    public static void Check(int sampleRate, int channels)
    {
        Check(sampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
    }
}
