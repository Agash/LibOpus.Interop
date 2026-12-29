namespace LibOpus.Interop.Ogg;

/// <summary>
/// Decodes an Ogg Opus stream into float samples, exactly the ones that are to be heard: without the encoder's pre-skip
/// and padding, with the header's gain, and with short losses concealed.
/// </summary>
/// <remarks>
/// When <see cref="ReadAsync"/> gives nothing more, <see cref="MoveToNextStreamAsync"/> goes on to a stream chained after
/// this one, which may have other channels.
/// </remarks>
public sealed class OggOpusDecoder : IAsyncDisposable
{
    private readonly OggOpusReader _reader;
    private float[] _decoded = [];
    private int _start;
    private int _end;
    private int _toConceal;
    private bool _hasPacket;

    private OggOpusDecoder(OggOpusReader reader, int sampleRate)
    {
        _reader = reader;
        SampleRate = sampleRate;
        Decoder = Prepare();
    }

    /// <summary>The rate of the samples.</summary>
    public int SampleRate { get; }

    /// <summary>The channels of the current stream, in the order its mapping family defines.</summary>
    public int Channels => Header.Mapping.Channels;

    /// <summary>The identification header.</summary>
    public OggOpusHeader Header => _reader.Header;

    /// <summary>The comment header.</summary>
    public OggOpusTags Tags => _reader.Tags;

    /// <summary>Whether the stream can be sought in.</summary>
    public bool CanSeek => _reader.CanSeek;

    /// <summary>The decoder at work, for its settings: a gain from the tags, or an <see cref="OpusModel"/>.</summary>
    public OpusPcmDecoder Decoder { get; private set; }

    /// <summary>Reads the headers of the first Opus stream, and on to its first audio.</summary>
    /// <param name="stream">The bytes.</param>
    /// <param name="sampleRate">The rate to decode at: 8000, 12000, 16000, 24000, 48000 or 96000 Hz.</param>
    /// <param name="leaveOpen">Whether they stay open when the decoder is disposed.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The decoder.</returns>
    /// <exception cref="InvalidDataException">There is no Opus stream, or its headers are invalid.</exception>
    public static async Task<OggOpusDecoder> OpenAsync(
        Stream stream,
        int sampleRate = OggOpus.SampleRate,
        bool leaveOpen = false,
        CancellationToken cancellationToken = default
    )
    {
        OpusFormat.Check(sampleRate);
        OggOpusReader reader = await OggOpusReader
            .OpenAsync(stream, leaveOpen, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            return new OggOpusDecoder(reader, sampleRate);
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Decodes on.</summary>
    /// <param name="pcm">Where the samples go, interleaved: a multiple of <see cref="Channels"/>.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The samples per channel written; less than asked for before the end, and 0 at the end of the stream.</returns>
    public async ValueTask<int> ReadAsync(
        Memory<float> pcm,
        CancellationToken cancellationToken = default
    )
    {
        int channels = Channels;
        if (pcm.IsEmpty || pcm.Length % channels != 0)
        {
            throw new ArgumentException(
                "The buffer holds a multiple of the channels.",
                nameof(pcm)
            );
        }

        while (_start == _end)
        {
            if (_toConceal > 0)
            {
                // Before the packet after the gap, which decodes from the state this leaves behind.
                Conceal();
            }
            else if (_hasPacket)
            {
                _hasPacket = false;
                Decode(_reader.Current);
            }
            else if (await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                // Concealment fades out within a fraction of a second; a longer gap is left out.
                _hasPacket = true;
                long lost = _reader.Current.LostSamples;
                _toConceal = lost <= OggOpus.SampleRate ? ToOutput(lost) : 0;
            }
            else
            {
                return 0;
            }
        }

        int samples = Math.Min(pcm.Length, _end - _start);
        _decoded.AsMemory(_start, samples).CopyTo(pcm);
        _start += samples;
        return samples / channels;
    }

    /// <summary>Goes to a position, decoding the 80 ms before it so that the audio there is right.</summary>
    /// <param name="position">The position in samples per channel at 48 kHz.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>A task that ends when the next read starts there.</returns>
    /// <exception cref="NotSupportedException">The bytes cannot be sought in.</exception>
    public async Task SeekAsync(long position, CancellationToken cancellationToken = default)
    {
        await _reader.SeekAsync(position, cancellationToken).ConfigureAwait(false);
        Decoder.Reset();
        DropDecoded();
    }

    /// <summary>The length of the stream in samples per channel at 48 kHz.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The length.</returns>
    /// <exception cref="NotSupportedException">The bytes cannot be sought in.</exception>
    public Task<long> GetLengthAsync(CancellationToken cancellationToken = default) =>
        _reader.GetLengthAsync(cancellationToken);

    /// <summary>Goes on to the Opus stream chained after this one, with a new <see cref="Decoder"/>.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>Whether there was one.</returns>
    /// <exception cref="InvalidDataException">Its headers are invalid.</exception>
    public async Task<bool> MoveToNextStreamAsync(CancellationToken cancellationToken = default)
    {
        DropDecoded();
        if (!await _reader.MoveToNextStreamAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        Decoder.Dispose();
        Decoder = Prepare();
        return true;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Decoder.Dispose();
        return _reader.DisposeAsync();
    }

    private OpusPcmDecoder Prepare()
    {
        // 120 ms, the longest a packet or one concealment lasts.
        _decoded = new float[SampleRate / 25 * 3 * Channels];
        return Header.CreateDecoder(SampleRate);
    }

    private void DropDecoded()
    {
        _start = 0;
        _end = 0;
        _toConceal = 0;
        _hasPacket = false;
    }

    private void Decode(OggOpusPacket packet)
    {
        int samples;
        try
        {
            samples = Decoder.Decode(packet.Data.Span, _decoded);
        }
        catch (OpusException damaged) when (damaged.Error == OpusError.InvalidPacket)
        {
            // A packet that does not decode is a lost one.
            samples = Decoder.Decode([], _decoded.AsSpan(0, ToOutput(packet.Duration) * Channels));
        }

        _start = ToOutput(packet.SkipStart) * Channels;
        _end = Math.Max(_start, (samples - ToOutput(packet.SkipEnd)) * Channels);
    }

    private void Conceal()
    {
        // libopus conceals in whole steps of 2.5 ms.
        int step = SampleRate / 400;
        int samples = Math.Min(_toConceal, _decoded.Length / Channels) / step * step;
        _toConceal = samples == 0 ? 0 : _toConceal - samples;
        _start = 0;
        _end =
            samples == 0
                ? 0
                : Decoder.Decode([], _decoded.AsSpan(0, samples * Channels)) * Channels;
    }

    private int ToOutput(long samples) => (int)(samples * SampleRate / OggOpus.SampleRate);
}
