using System.Buffers;
using System.IO.Pipelines;

namespace Toolbox.Host.Share;

/// <summary>Zählt den Speicher, den die Bodys aller Besucher ohne Anmeldung zusammen belegen, und begrenzt ihn.</summary>
public sealed class PublicBodies
{
    /// <summary>
    /// Reicht für 16 der größten erlaubten Bodys zugleich. Mehr nützt niemandem: Die Module nehmen kurze Meldungen an, und den
    /// Speicher des Containers brauchen der Kern und alle Module. Geht er aus, nimmt der Port keine Verbindungen mehr an.
    /// </summary>
    private const long MaxHeld = 16L << 20;

    private long _held;

    public long Held => Interlocked.Read(ref _held);

    /// <summary>Ein leerer Body. Wer ihn freigibt, gibt den ganzen Platz zurück.</summary>
    internal PublicBody Create(int max) => new(this, max);

    internal bool TryTake(int bytes)
    {
        if (Interlocked.Add(ref _held, bytes) <= MaxHeld)
            return true;
        Release(bytes);
        return false;
    }

    internal void Release(int bytes) => Interlocked.Add(ref _held, -bytes);
}

/// <summary>Wächst mit dem, was wirklich ankommt, nicht mit der angekündigten Länge.</summary>
internal sealed class PublicBody(PublicBodies all, int max) : IDisposable
{
    private byte[] _bytes = [];
    private int _length;

    /// <summary>Endet auch, wenn jemand das Lesen mit <see cref="PipeReader.CancelPendingRead"/> abbricht.</summary>
    /// <returns>Mit welchem Status es scheitert; null, wenn alles da ist.</returns>
    public async Task<int?> ReadAsync(PipeReader source, CancellationToken ct)
    {
        while (true)
        {
            var result = await source.ReadAsync(ct);
            var status = result.IsCanceled ? StatusCodes.Status408RequestTimeout : TryAdd(result.Buffer);
            source.AdvanceTo(result.Buffer.End);
            if (status is not null || result.IsCompleted)
                return status;
        }
    }

    private int? TryAdd(ReadOnlySequence<byte> more)
    {
        if (_length + more.Length > max)
            return StatusCodes.Status413PayloadTooLarge;
        while (_length + more.Length > _bytes.Length)
            if (!TryGrow())
                return StatusCodes.Status503ServiceUnavailable;
        more.CopyTo(_bytes.AsSpan(_length));
        _length += (int)more.Length;
        return null;
    }

    public Stream Open() => new MemoryStream(_bytes, 0, _length, writable: false);

    public void Dispose()
    {
        all.Release(_bytes.Length);
        _bytes = [];
    }

    private bool TryGrow()
    {
        var size = Math.Min(Math.Max(4096, _bytes.Length * 2), max);
        if (!all.TryTake(size))
            return false;
        // Beim Umkopieren gibt es beide, deshalb wird der alte Platz erst danach frei.
        var before = _bytes.Length;
        Array.Resize(ref _bytes, size);
        all.Release(before);
        return true;
    }
}
