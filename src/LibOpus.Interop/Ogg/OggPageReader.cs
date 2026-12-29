using System.Buffers;

namespace LibOpus.Interop.Ogg;

// Finds the pages in a stream of bytes. Whatever is not an intact page is skipped, so reading may start anywhere and goes
// on after damage (RFC 3533 section 6 on recapture).
internal sealed class OggPageReader(Stream stream) : IDisposable
{
    private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(2 * OggPage.MaxLength);
    private long _bufferOffset = stream.CanSeek ? stream.Position : 0;
    private int _start;
    private int _end;

    public OggPage Current { get; private set; }

    // Continues with the page that starts at the offset, or the first one after it.
    public void Seek(long offset)
    {
        _bufferOffset = stream.Seek(offset, SeekOrigin.Begin);
        _start = 0;
        _end = 0;
    }

    public async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        while (true)
        {
            int length = OggPage.Measure(Buffered);
            if (length == 0 || length > _end - _start)
            {
                if (await FillAsync(cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                // The end of the stream. A page cut short there may be damage with a real page in what follows.
                if (_end - _start < OggPage.HeaderLength)
                {
                    return false;
                }

                SkipToCapture();
                continue;
            }

            if (length > 0 && OggPage.IsIntact(Buffered[..length]))
            {
                Current = new OggPage(_buffer.AsMemory(_start, length), _bufferOffset + _start);
                _start += length;
                return true;
            }

            SkipToCapture();
        }
    }

    public void Dispose()
    {
        if (_buffer is { } buffer)
        {
            _buffer = null;
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private ReadOnlySpan<byte> Buffered => _buffer.AsSpan(_start, _end - _start);

    // To the next place a page could start, past the one that turned out not to be a page.
    private void SkipToCapture()
    {
        ReadOnlySpan<byte> rest = Buffered[1..];
        int next = rest.IndexOf(OggPage.Capture);

        // The last bytes may be the beginning of a capture pattern.
        _start += 1 + (next >= 0 ? next : Math.Max(0, rest.Length - (OggPage.Capture.Length - 1)));
    }

    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        byte[] buffer = _buffer!;
        if (buffer.Length - _start < OggPage.MaxLength)
        {
            buffer.AsSpan(_start, _end - _start).CopyTo(buffer);
            _bufferOffset += _start;
            _end -= _start;
            _start = 0;
        }

        int read = await stream
            .ReadAsync(buffer.AsMemory(_end), cancellationToken)
            .ConfigureAwait(false);
        _end += read;
        return read > 0;
    }
}
