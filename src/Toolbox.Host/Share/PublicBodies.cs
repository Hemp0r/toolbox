using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Share;

/// <summary>
/// Zählt den Speicher, den die Bodys aller Besucher ohne Anmeldung zusammen belegen, und begrenzt ihn, auch je Absender.
/// </summary>
public sealed class PublicBodies
{
    /// <summary>
    /// Reicht für 16 der größten erlaubten Bodys zugleich. Mehr nützt niemandem: Die Module nehmen kurze Meldungen an, und den
    /// Speicher des Containers brauchen der Kern und alle Module. Geht er aus, nimmt der Port keine Verbindungen mehr an.
    /// </summary>
    private const long MaxHeld = 16L << 20;

    /// <summary>Sonst genügte ein einziger, damit niemand sonst etwas schicken kann. Reicht für drei der größten zugleich.</summary>
    private const long MaxPerSender = MaxHeld / 4;

    private readonly Lock _lock = new();

    // Nur wer gerade etwas belegt. So wächst die Liste nie über das hinaus, was auch die Bodys begrenzt.
    private readonly Dictionary<IPAddress, long> _senders = [];
    private long _held;

    public long Held
    {
        get
        {
            lock (_lock)
                return _held;
        }
    }

    /// <summary>Wie viele Absender gerade etwas belegen.</summary>
    public int Senders
    {
        get
        {
            lock (_lock)
                return _senders.Count;
        }
    }

    /// <summary>Ein leerer Body. Wer ihn freigibt, gibt den ganzen Platz zurück.</summary>
    internal PublicBody Create(IPAddress? sender, int max) => new(this, SenderLimiter.Key(sender), max);

    internal bool TryTake(IPAddress sender, int bytes)
    {
        lock (_lock)
        {
            var own = _senders.GetValueOrDefault(sender) + bytes;
            if (own > MaxPerSender || _held + bytes > MaxHeld)
                return false;
            _senders[sender] = own;
            _held += bytes;
            return true;
        }
    }

    internal void Release(IPAddress sender, int bytes)
    {
        if (bytes == 0)
            return;
        lock (_lock)
        {
            _held -= bytes;
            if ((_senders[sender] -= bytes) == 0)
                _senders.Remove(sender);
        }
    }
}

/// <summary>Wächst mit dem, was wirklich ankommt, nicht mit der angekündigten Länge.</summary>
internal sealed class PublicBody(PublicBodies all, IPAddress sender, int max) : IDisposable
{
    private byte[]? _bytes = [];

    public int Length { get; private set; }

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

    /// <summary>Für ein Modul im Kern. Der Strom hält den Speicher fest, er darf den Body also nicht überleben.</summary>
    public Stream Open() => new MemoryStream(Bytes, 0, Length, writable: false);

    /// <summary>Für ein Modul im eigenen Prozess. Hat es alles, ist der Platz frei, auch wenn seine Antwort noch lange dauert.</summary>
    public HttpContent HandOver() => new HandedOver(this);

    public void Dispose()
    {
        // Genau einmal, auch wenn Weiterleitung und Anfrage zugleich enden.
        if (Interlocked.Exchange(ref _bytes, null) is { } bytes)
            all.Release(sender, bytes.Length);
    }

    private byte[] Bytes => _bytes ?? throw new IOException("The body was already handed over.");

    private int? TryAdd(ReadOnlySequence<byte> more)
    {
        if (Length + more.Length > max)
            return StatusCodes.Status413PayloadTooLarge;
        while (Length + more.Length > Bytes.Length)
            if (!TryGrow())
                return StatusCodes.Status503ServiceUnavailable;
        more.CopyTo(Bytes.AsSpan(Length));
        Length += (int)more.Length;
        return null;
    }

    private bool TryGrow()
    {
        var before = Bytes;
        var size = Math.Min(Math.Max(4096, before.Length * 2), max);
        if (!all.TryTake(sender, size))
            return false;
        // Beim Umkopieren gibt es beide, deshalb wird der alte Platz erst danach frei.
        var grown = new byte[size];
        before.AsSpan(0, Length).CopyTo(grown);
        _bytes = grown;
        all.Release(sender, before.Length);
        return true;
    }

    private sealed class HandedOver(PublicBody body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            try
            {
                await stream.WriteAsync(body.Bytes.AsMemory(0, body.Length), ct);
            }
            finally
            {
                body.Dispose();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = body.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            body.Dispose();
            base.Dispose(disposing);
        }
    }
}
