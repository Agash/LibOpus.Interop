using System.Buffers;

namespace LibOpus.Interop.Ogg;

// The packets that end on a page, those that began on earlier pages included (RFC 3533 section 5).
internal sealed class OggOpusPageContent
{
    private readonly ArrayBufferWriter<byte> _split = new();
    private readonly Entry[] _entries = new Entry[255];
    private ReadOnlyMemory<byte> _body;
    private int _count;
    private int _next;
    private int _unfinishedFrom;
    private bool _hasSplit;
    private uint? _sequence;

    // The samples per channel at 48 kHz of the packets.
    public long Duration { get; private set; }

    public void Clear()
    {
        _count = 0;
        _next = 0;
        _hasSplit = false;
        _sequence = null;
        _unfinishedFrom = 0;
        _body = default;
    }

    // The packet's data is valid until KeepUnfinished.
    public bool TryTake(out ReadOnlyMemory<byte> packet, out int duration)
    {
        if (_next == _count)
        {
            packet = default;
            duration = 0;
            return false;
        }

        Entry entry = _entries[_next++];
        packet = entry.IsSplit ? _split.WrittenMemory : _body.Slice(entry.Offset, entry.Length);
        duration = entry.Duration;
        return true;
    }

    // Before the page's memory is reused: the beginning of a packet at its end moves out of it.
    public void KeepUnfinished()
    {
        if (_unfinishedFrom < _body.Length)
        {
            _split.ResetWrittenCount();
            _split.Write(_body.Span[_unfinishedFrom..]);
            _hasSplit = true;
        }

        _body = default;
        _unfinishedFrom = 0;
    }

    // Whether any packet ends on the page.
    public bool Load(OggPage page)
    {
        // Without the page before, what a page continues has lost its beginning.
        _hasSplit &= page.IsContinued && _sequence is { } sequence && page.Sequence == sequence + 1;
        _sequence = page.Sequence;
        _body = page.Body;
        _count = 0;
        _next = 0;
        Duration = 0;
        bool continues = page.IsContinued;
        int start = 0;
        int end = 0;
        foreach (byte segment in page.Lacing)
        {
            end += segment;
            if (segment == byte.MaxValue)
            {
                continue;
            }

            Add(start, end - start, continues);
            continues = false;
            start = end;
        }

        if (continues && _hasSplit)
        {
            // The whole page is the middle of a packet.
            _split.Write(_body.Span);
        }

        _unfinishedFrom = continues ? _body.Length : start;
        return _count > 0;
    }

    private void Add(int offset, int length, bool continues)
    {
        ReadOnlySpan<byte> packet = _body.Span.Slice(offset, length);
        if (continues)
        {
            if (!_hasSplit)
            {
                return;
            }

            _split.Write(packet);
            _hasSplit = false;
            packet = _split.WrittenSpan;
        }

        // What is not an Opus packet has no duration and is left out; the granule position tells what is missing.
        int duration = OpusPacket.MeasureSamples(packet, OggOpus.SampleRate);
        if (duration > 0)
        {
            _entries[_count++] = new Entry(offset, length, duration, continues);
            Duration += duration;
        }
    }

    private readonly record struct Entry(int Offset, int Length, int Duration, bool IsSplit);
}
