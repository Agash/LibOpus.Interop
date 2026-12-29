using System.Numerics.Tensors;

namespace LibOpus.Interop;

/// <summary>
/// Changes the sample rate of a stream of audio to one Opus codes, or from one it decodes to: 44.1 kHz to 48 kHz and any
/// other pair. Up to 90% of the lower rate's half everything passes unchanged; what lies beyond 110% of it, and would come
/// back as an alias or image, is at least 90 dB down.
/// </summary>
/// <remarks>
/// Output samples lie exactly where the ratio of the rates puts them, from the first input sample on, however the input is
/// cut into calls. <see cref="Resample"/> allocates nothing. One thread uses a resampler at a time.
/// </remarks>
public sealed class OpusResampler
{
    // A Kaiser window of this shape has side lobes 100 dB down, and with this many taps the filter goes from passing to
    // stopping within 15% of the lower rate's half, with the half in the middle.
    private const double KaiserShape = 10;
    private const int BaseHalfTaps = 44;

    // Ratios with more phases than this, which only unusual rates have, blend the two nearest: an error of -115 dB.
    private const int MaxPhases = 1024;

    // How much input is taken into the history at once.
    private const int BlockFrames = 1024;

    private readonly int _halfTaps;
    private readonly int _phases;
    private readonly int _step;
    private readonly int _rows;
    private readonly float[] _filter;
    private readonly float[] _history;
    private readonly int _historyFrames;
    private int _filled;
    private int _start;
    private int _phase;
    private long _consumed;
    private long _produced;

    /// <summary>Creates a resampler.</summary>
    /// <param name="inputRate">The rate of what goes in, in Hz.</param>
    /// <param name="outputRate">The rate of what comes out, in Hz.</param>
    /// <param name="channels">The channels of both.</param>
    public OpusResampler(int inputRate, int outputRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, byte.MaxValue);

        // Beyond this the filter would need megabytes for a conversion nobody hears a use for.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(inputRate, outputRate * 256L);
        InputRate = inputRate;
        OutputRate = outputRate;
        Channels = channels;
        int divisor = GreatestCommonDivisor(inputRate, outputRate);
        _phases = outputRate / divisor;
        _step = inputRate / divisor;
        _rows = Math.Min(_phases, MaxPhases);

        // Going down, the filter cuts at the output's half and grows by the same factor.
        double cutoff = Math.Min(1, (double)outputRate / inputRate);
        _halfTaps = inputRate == outputRate ? 1 : (int)Math.Ceiling(BaseHalfTaps / cutoff);
        _filter = CreateFilter(_rows, _halfTaps, cutoff);
        _historyFrames = (2 * _halfTaps) + BlockFrames;
        _history = new float[_historyFrames * channels];
        Reset();
    }

    /// <summary>The rate of what goes in, in Hz.</summary>
    public int InputRate { get; }

    /// <summary>The rate of what comes out, in Hz.</summary>
    public int OutputRate { get; }

    /// <summary>The channels.</summary>
    public int Channels { get; }

    /// <summary>The input samples per channel the filter has to see past a sample before it can give it.</summary>
    public int Lookahead => _halfTaps;

    /// <summary>The most samples per channel <see cref="Resample"/> or <see cref="Flush"/> writes.</summary>
    /// <param name="inputSamples">The samples per channel given; 0 for <see cref="Flush"/>.</param>
    /// <returns>The samples per channel.</returns>
    public int GetMaxOutput(int inputSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputSamples);
        return checked((int)(((inputSamples + (long)_halfTaps) * _phases / _step) + 1));
    }

    /// <summary>Converts the next part of the stream.</summary>
    /// <param name="input">The samples, interleaved: a multiple of <see cref="Channels"/>.</param>
    /// <param name="output">Where the result goes, interleaved; <see cref="GetMaxOutput"/> tells how much there can be.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="ArgumentException">The input is not whole, or the output is too short.</exception>
    public int Resample(ReadOnlySpan<float> input, Span<float> output)
    {
        (int frames, int rest) = int.DivRem(input.Length, Channels);
        if (rest != 0)
        {
            throw new ArgumentException(
                "The samples do not divide into the channels.",
                nameof(input)
            );
        }

        // Checked before anything is taken in, so a refused call changes nothing.
        ThrowIfShort(output, CountReady(frames));
        _consumed += frames;
        int written = 0;
        while (!input.IsEmpty)
        {
            int taken = Math.Min(input.Length / Channels, _historyFrames - _filled);
            Append(input[..(taken * Channels)], taken);
            input = input[(taken * Channels)..];
            written += Filter(output[(written * Channels)..], int.MaxValue);
        }

        return written;
    }

    /// <summary>Ends the stream: gives the samples that waited for later input, and is ready for another stream.</summary>
    /// <param name="output">Where they go, interleaved; <see cref="GetMaxOutput"/> of 0 tells how many there can be.</param>
    /// <returns>The samples per channel written.</returns>
    /// <exception cref="ArgumentException">The output is too short.</exception>
    public int Flush(Span<float> output)
    {
        // As many as lie before the end of the input.
        long total = ((_consumed * _phases) + _step - 1) / _step;
        int remaining = (int)(total - _produced);
        ThrowIfShort(output, remaining);
        int written = 0;
        while (written < remaining)
        {
            int silence = Math.Min(_halfTaps, _historyFrames - _filled);
            for (int c = 0; c < Channels; c++)
            {
                Lane(c).Slice(_filled, silence).Clear();
            }

            _filled += silence;
            written += Filter(output[(written * Channels)..], remaining - written);
        }

        Reset();
        return written;
    }

    /// <summary>Forgets what has been heard, for another stream.</summary>
    public void Reset()
    {
        // Silence before the first sample, which the first window has in its middle.
        Array.Clear(_history);
        _filled = _halfTaps - 1;
        _start = 0;
        _phase = 0;
        _consumed = 0;
        _produced = 0;
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }

    // One row of taps for each phase, and one more to blend the last with.
    private static float[] CreateFilter(int rows, int halfTaps, double cutoff)
    {
        int taps = 2 * halfTaps;
        float[] filter = new float[(rows + 1) * taps];
        double[] weights = new double[taps];
        for (int row = 0; row <= rows; row++)
        {
            double sum = 0;
            for (int k = 0; k < taps; k++)
            {
                double x = k - halfTaps + 1 - ((double)row / rows);
                double angle = Math.PI * cutoff * x;
                double sinc = x == 0 ? 1 : Math.Sin(angle) / angle;
                double edge = x / halfTaps;
                weights[k] =
                    Math.Abs(edge) >= 1
                        ? 0
                        : sinc * Bessel(KaiserShape * Math.Sqrt(1 - (edge * edge)));
                sum += weights[k];
            }

            // Each phase passes a constant signal unchanged, so the level does not ripple from one to the next.
            for (int k = 0; k < taps; k++)
            {
                filter[(row * taps) + k] = (float)(weights[k] / sum);
            }
        }

        return filter;
    }

    // The modified Bessel function of the first kind and order zero, which the Kaiser window is made of.
    private static double Bessel(double x)
    {
        double sum = 1;
        double term = 1;
        for (int k = 1; term > sum * 1e-16; k++)
        {
            double factor = x / (2 * k);
            term *= factor * factor;
            sum += term;
        }

        return sum;
    }

    private Span<float> Lane(int channel) =>
        _history.AsSpan(channel * _historyFrames, _historyFrames);

    // The samples per channel that can be given once this much more input is there.
    private int CountReady(int frames)
    {
        long last = _filled + (long)frames - (2 * _halfTaps) - _start;
        return last < 0
            ? 0
            : checked((int)((((last * _phases) + _phases - 1 - _phase) / _step) + 1));
    }

    private void ThrowIfShort(Span<float> output, int frames)
    {
        if (output.Length < (long)frames * Channels)
        {
            throw new ArgumentException("The output is shorter than the result.", nameof(output));
        }
    }

    private void Append(ReadOnlySpan<float> input, int frames)
    {
        for (int c = 0; c < Channels; c++)
        {
            Span<float> lane = Lane(c).Slice(_filled, frames);
            for (int i = 0; i < lane.Length; i++)
            {
                lane[i] = input[(i * Channels) + c];
            }
        }

        _filled += frames;
    }

    private int Filter(Span<float> output, int limit)
    {
        int taps = 2 * _halfTaps;
        int count = Math.Min(CountReady(0), limit);
        int start = _start;
        int phase = _phase;
        for (int c = 0; c < Channels; c++)
        {
            ReadOnlySpan<float> lane = Lane(c);
            start = _start;
            phase = _phase;
            for (int i = 0; i < count; i++)
            {
                output[(i * Channels) + c] = Sample(lane.Slice(start, taps), phase);
                phase += _step;
                start += phase / _phases;
                phase %= _phases;
            }
        }

        _start = start;
        _phase = phase;
        _produced += count;
        Discard();
        return count;
    }

    private float Sample(ReadOnlySpan<float> window, int phase)
    {
        if (_rows == _phases)
        {
            return TensorPrimitives.Dot(
                window,
                _filter.AsSpan(phase * window.Length, window.Length)
            );
        }

        double position = (double)phase * _rows / _phases;
        int row = (int)position;
        float blend = (float)(position - row);
        float low = TensorPrimitives.Dot(
            window,
            _filter.AsSpan(row * window.Length, window.Length)
        );
        float high = TensorPrimitives.Dot(
            window,
            _filter.AsSpan((row + 1) * window.Length, window.Length)
        );
        return low + ((high - low) * blend);
    }

    // Moves what later windows need to the front.
    private void Discard()
    {
        int unused = Math.Min(_start, _filled);
        for (int c = 0; c < Channels; c++)
        {
            Span<float> lane = Lane(c);
            lane[unused.._filled].CopyTo(lane);
        }

        _start -= unused;
        _filled -= unused;
    }
}
