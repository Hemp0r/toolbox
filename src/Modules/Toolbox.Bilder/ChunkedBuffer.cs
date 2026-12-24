namespace Toolbox.Bilder;

/// <summary>
/// Sammelt das fertige Bild in Stücken. Ein MemoryStream verdoppelt sich beim Wachsen und bräuchte für ein großes
/// PNG zeitweise das Dreifache.
/// </summary>
internal sealed class ChunkedBuffer : Stream
{
    private const int ChunkBytes = 1 << 20;

    private readonly List<byte[]> _chunks = [];
    private long _length;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _length;

    public override long Position
    {
        get => _length;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            var used = (int)(_length % ChunkBytes);
            if (used == 0)
                _chunks.Add(new byte[ChunkBytes]);
            var part = data[..Math.Min(data.Length, ChunkBytes - used)];
            part.CopyTo(_chunks[^1].AsSpan(used));
            _length += part.Length;
            data = data[part.Length..];
        }
    }

    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
    {
        var left = _length;
        foreach (var chunk in _chunks)
        {
            var count = (int)Math.Min(left, ChunkBytes);
            await destination.WriteAsync(chunk.AsMemory(0, count), ct);
            left -= count;
        }
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
