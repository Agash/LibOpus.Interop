namespace LibOpus.Interop.Tests.Ogg;

// Bytes that arrive in pieces, as from a connection.
internal sealed class ChunkedStream(byte[] data, int chunk, bool canSeek)
    : MemoryStream(data, writable: false)
{
    public override bool CanSeek { get; } = canSeek;

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], cancellationToken);
}
