using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// Brings float samples beyond [-1, 1] back into it smoothly (libopus <c>opus_pcm_soft_clip</c>), before they are turned
/// into integers. The 16-bit decode does this itself.
/// </summary>
/// <param name="channels">The channels, whose clipping continues from one call to the next.</param>
public sealed class OpusSoftClipper(int channels)
{
    private readonly float[] _memory =
        channels > 0
            ? new float[channels]
            : throw new ArgumentOutOfRangeException(nameof(channels));

    /// <summary>Clips samples in place.</summary>
    /// <param name="pcm">The samples, interleaved.</param>
    public void Clip(Span<float> pcm)
    {
        (int frames, int rest) = int.DivRem(pcm.Length, _memory.Length);
        if (rest != 0)
        {
            throw new ArgumentException(
                "The samples do not divide into the channels.",
                nameof(pcm)
            );
        }

        unsafe
        {
            // SAFETY: both are pinned, the samples are whole frames, and the memory has a value for each channel.
            fixed (float* samples = pcm)
            fixed (float* memory = _memory)
            {
                opus_pcm_soft_clip(samples, frames, _memory.Length, memory);
            }
        }
    }
}
