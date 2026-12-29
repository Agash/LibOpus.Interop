using System.Buffers;

namespace LibOpus.Interop.Ogg;

/// <summary>
/// Reads the packets of an Ogg Opus stream (RFC 7845): from a file, or live from a connection. Other streams multiplexed
/// with it are passed over, and so is damage. <see cref="OggOpusDecoder"/> gives the audio instead.
/// </summary>
public sealed class OggOpusReader : IAsyncDisposable
{
    // RFC 7845 section 4.6: a decoder needs 80 ms before a sought position to converge.
    private const int PreRoll = 80 * OggOpus.SampleRate / 1000;

    // Where bisection gives way to reading on: about a page of the largest size.
    private const int LinearDistance = 1 << 16;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly OggPageReader _pages;
    private readonly OggOpusPageContent _content = new();
    private bool _pageIsPending;
    private bool _ended;
    private bool _isStart;
    private bool _wasSought;
    private uint _serial;
    private long _dataOffset;
    private long _firstGranule;
    private long _granule;
    private long _neededFrom;
    private long _audibleFrom;
    private long _audibleTo;
    private long _lost;

    private OggOpusReader(Stream stream, bool leaveOpen)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _pages = new OggPageReader(stream);
    }

    /// <summary>The identification header.</summary>
    // ! OpenAsync sets it before anyone gets the reader.
    public OggOpusHeader Header { get; private set; } = null!;

    /// <summary>The comment header.</summary>
    // ! OpenAsync sets it before anyone gets the reader.
    public OggOpusTags Tags { get; private set; } = null!;

    /// <summary>The packet <see cref="ReadAsync"/> read.</summary>
    public OggOpusPacket Current { get; private set; }

    /// <summary>Whether the stream can be sought in.</summary>
    public bool CanSeek => _stream.CanSeek;

    /// <summary>Reads the headers of the first Opus stream, and on to its first audio.</summary>
    /// <param name="stream">The bytes.</param>
    /// <param name="leaveOpen">Whether they stay open when the reader is disposed.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The reader, before the first packet.</returns>
    /// <exception cref="InvalidDataException">There is no Opus stream, or its headers are invalid.</exception>
    public static async Task<OggOpusReader> OpenAsync(
        Stream stream,
        bool leaveOpen = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(stream);
        OggOpusReader reader = new(stream, leaveOpen);
        try
        {
            return await reader.MoveToNextStreamAsync(cancellationToken).ConfigureAwait(false)
                ? reader
                : throw new InvalidDataException("The data has no Ogg Opus stream.");
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Goes on to the Opus stream chained after this one, as an internet radio station starts one for each track. Its
    /// headers, channels included, may differ.
    /// </summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>Whether there was one.</returns>
    /// <exception cref="InvalidDataException">Its headers are invalid.</exception>
    public async Task<bool> MoveToNextStreamAsync(CancellationToken cancellationToken = default)
    {
        while (_pageIsPending || await _pages.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            _pageIsPending = false;
            OggPage page = _pages.Current;
            if (IsHeader(page))
            {
                _serial = page.Serial;
                Header = OggOpusHeader.Parse(page.Body.Span);
                Tags = await ReadTagsAsync(page.Sequence, cancellationToken).ConfigureAwait(false);
                _isStart = true;
                _wasSought = false;
                _neededFrom = 0;
                _audibleTo = long.MaxValue;
                _lost = 0;
                _ended = false;
                if (!await ReadPageAsync(cancellationToken).ConfigureAwait(false))
                {
                    _ended = true;
                }

                return true;
            }
        }

        _ended = true;
        _content.Clear();
        return false;
    }

    /// <summary>Reads the next packet into <see cref="Current"/>.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>False at the end of the stream.</returns>
    public async ValueTask<bool> ReadAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            while (_content.TryTake(out ReadOnlyMemory<byte> packet, out int duration))
            {
                long start = _granule;
                _granule += duration;
                if (_granule <= _neededFrom)
                {
                    continue;
                }

                Current = new OggOpusPacket(
                    packet,
                    start - _firstGranule - Header.PreSkip,
                    duration,
                    (int)Math.Clamp(_audibleFrom - start, 0, duration),
                    (int)Math.Clamp(_granule - _audibleTo, 0, duration),
                    _lost
                );
                _lost = 0;
                return true;
            }

            if (_ended || !await ReadPageAsync(cancellationToken).ConfigureAwait(false))
            {
                _ended = true;
                return false;
            }
        }
    }

    /// <summary>Goes to a position, so that the next packets are the ones needed to hear it.</summary>
    /// <param name="position">
    /// The position in samples per channel at 48 kHz from the start of what is heard. The packets of the 80 ms before it
    /// come first, with all they decode to in <see cref="OggOpusPacket.SkipStart"/>: a decoder, reset, needs them to
    /// converge.
    /// </param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>A task that ends when the reader is there.</returns>
    /// <exception cref="NotSupportedException">The bytes cannot be sought in.</exception>
    public async Task SeekAsync(long position, CancellationToken cancellationToken = default)
    {
        ThrowIfNotSeekable();
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        long target = _firstGranule + Header.PreSkip + position;

        // The packet that a page ends without finishing is lost to the seek, so a longest one is allowed for.
        long goal = target - PreRoll - OpusPacket.MaxSamplesPerChannel;
        long low = _dataOffset;
        long lowGranule = _firstGranule;
        long high = _stream.Length;
        using (OggPageReader scan = new(_stream))
        {
            while (high - low > LinearDistance)
            {
                long middle = low + ((high - low) / 2);
                (long Granule, long End)? found = await FindGranuleAsync(
                        scan,
                        middle,
                        high,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (found is { } page && page.Granule <= goal)
                {
                    low = page.End;
                    lowGranule = page.Granule;
                }
                else
                {
                    high = middle;
                }
            }
        }

        _pages.Seek(low);
        _content.Clear();
        _pageIsPending = false;
        _ended = false;
        _isStart = false;
        _wasSought = true;
        _granule = lowGranule;
        _neededFrom = target - PreRoll;
        _audibleFrom = target;
        _audibleTo = long.MaxValue;
        _lost = 0;
    }

    /// <summary>
    /// The length of what is heard, in samples per channel at 48 kHz, read from the last page. The reader stays where it is.
    /// </summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The length.</returns>
    /// <exception cref="NotSupportedException">The bytes cannot be sought in.</exception>
    public async Task<long> GetLengthAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfNotSeekable();
        long resume = _stream.Position;
        long last = _firstGranule;
        using (OggPageReader scan = new(_stream))
        {
            // From the end in steps, each reaching to where the one before began.
            for (long end = _stream.Length; end > _dataOffset && last == _firstGranule; )
            {
                long start = Math.Max(_dataOffset, end - LinearDistance);
                (long Granule, long End)? found = (last, start);
                while (found is { } page)
                {
                    last = page.Granule;
                    found = await FindGranuleAsync(scan, page.End, end, cancellationToken)
                        .ConfigureAwait(false);
                }

                end = start;
            }
        }

        _stream.Position = resume;
        return Math.Max(0, last - _firstGranule - Header.PreSkip);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _pages.Dispose();
        return _leaveOpen ? ValueTask.CompletedTask : _stream.DisposeAsync();
    }

    private static bool IsHeader(OggPage page) =>
        page.IsBeginning && OggOpusHeader.IsHeader(page.Body.Span);

    private void ThrowIfNotSeekable()
    {
        if (!_stream.CanSeek)
        {
            throw new NotSupportedException("The stream cannot be sought in.");
        }
    }

    // Section 5.2: the comment header follows on pages of its own.
    private async Task<OggOpusTags> ReadTagsAsync(
        uint sequence,
        CancellationToken cancellationToken
    )
    {
        // Section 5.2 lets a reader refuse more than 120 MiB, which leaves room for any cover.
        const int MaxTagsLength = 125_829_120;
        ArrayBufferWriter<byte> packet = new();
        while (await _pages.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            OggPage page = _pages.Current;
            if (page.Serial != _serial)
            {
                continue;
            }

            if (page.Sequence != ++sequence || packet.WrittenCount > MaxTagsLength)
            {
                break;
            }

            // The page's body is the packet's next part whole: nothing else may be on these pages.
            packet.Write(page.Body.Span);
            if (page.Lacing.ContainsAnyExcept(byte.MaxValue))
            {
                _dataOffset = page.End;
                _content.Clear();
                return OggOpusTags.Parse(packet.WrittenSpan);
            }
        }

        throw new InvalidDataException(
            "The stream has no whole comment header after its identification header."
        );
    }

    // The next page of the stream that ends a packet, with its audio placed in time; false at the end.
    private async ValueTask<bool> ReadPageAsync(CancellationToken cancellationToken)
    {
        while (!_ended)
        {
            _content.KeepUnfinished();
            if (!await _pages.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            OggPage page = _pages.Current;
            if (IsHeader(page))
            {
                // Every multiplexed stream begins before the first audio, so one that begins here is chained. One that
                // begins before is another stream alongside, unless it takes this one's place.
                if (!_isStart || page.Serial == _serial)
                {
                    _pageIsPending = true;
                    return false;
                }

                continue;
            }

            if (page.Serial != _serial)
            {
                continue;
            }

            _ended = page.IsEnd;
            if (_content.Load(page))
            {
                Place(page);
                return true;
            }
        }

        return false;
    }

    // Section 4: a page's granule position is the count of samples decoded up to its last finished packet.
    private void Place(OggPage page)
    {
        long granule = page.Granule;
        long duration = _content.Duration;
        if (granule == OggPage.NoGranule)
        {
            return;
        }

        if (_isStart)
        {
            // Section 4.5: a live stream may start past zero. Less than the packets hold can only be the end's trimming.
            _firstGranule = Math.Max(0, granule - duration);
            _granule = _firstGranule;
            _audibleFrom = _firstGranule + Header.PreSkip;
            _isStart = false;
        }
        else if (granule > _granule + duration)
        {
            if (!_wasSought)
            {
                _lost += granule - duration - _granule;
            }

            _granule = granule - duration;
        }

        _wasSought = false;
        if (page.IsEnd)
        {
            _audibleTo = granule;
        }
    }

    // The first page of the stream at or after an offset, and before a limit, that has a granule position.
    private async ValueTask<(long Granule, long End)?> FindGranuleAsync(
        OggPageReader scan,
        long offset,
        long limit,
        CancellationToken cancellationToken
    )
    {
        scan.Seek(offset);
        while (
            await scan.ReadAsync(cancellationToken).ConfigureAwait(false)
            && scan.Current.Offset < limit
        )
        {
            if (scan.Current.Serial == _serial && scan.Current.Granule != OggPage.NoGranule)
            {
                return (scan.Current.Granule, scan.Current.End);
            }
        }

        return null;
    }
}
