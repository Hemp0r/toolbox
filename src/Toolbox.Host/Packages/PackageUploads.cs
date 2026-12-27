using Toolbox.Abstractions;

namespace Toolbox.Host.Packages;

/// <summary>Der Teil passt nicht an das, was schon da ist.</summary>
/// <param name="offset">Hier geht es weiter.</param>
public sealed class WrongOffsetException(long offset) : Exception, IExplained
{
    public long Offset { get; } = offset;

    public Text Explanation => T($"{Offset} bytes of this package have already arrived.");

    public override string Message => Explanation.ToString();
}

/// <summary>
/// Nimmt Pakete in Teilen entgegen, immer nur eines zugleich. Einen Neustart überlebt keines, denn dabei wird der Nebenordner
/// geleert.
/// </summary>
/// <param name="allowed">Voreingestellt aus: Wer eine Admin-Sitzung erbeutet, könnte sonst eigenen Code einspielen.</param>
public sealed class PackageUploads(ModuleStorage storage, PackageStore store, bool allowed, TimeProvider time) : IDisposable
{
    public const long MaxBytes = 200L << 20;

    /// <summary>Der Proxy lässt nach der Anleitung nur 32 MB durch.</summary>
    public const int MaxPartBytes = 20 << 20;

    // Für die ZIP. Ob das Entpackte passt, zeigt sich erst dabei.
    private const long KeepFree = 100L << 20;

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private Upload? _current;

    public bool Allowed => allowed;

    /// <summary>Beginnt ein neues Paket. Ein angefangenes verfällt.</summary>
    /// <exception cref="RejectedException">Hochladen ist aus, oder die Größe geht nicht.</exception>
    public Guid Create(long size)
    {
        if (!allowed)
            throw new RejectedException(
                T($"Uploading packages is turned off. On the server, Modules__AllowUpload=true allows it."),
                StatusCodes.Status403Forbidden);
        if (size > MaxBytes)
            throw new RejectedException(T($"A package can be at most 200 MB."), StatusCodes.Status413PayloadTooLarge);
        if (size < 1)
            throw new RejectedException(T($"The file is empty."));

        var file = storage.NewStagingPath();
        RefuseIfFull(storage, size);
        File.Create(file).Dispose();
        var upload = new Upload(file, size);
        upload.Expiry = time.CreateTimer(_ => Drop(upload), null, Lifetime, Timeout.InfiniteTimeSpan);
        Upload? before;
        lock (_lock)
            (before, _current) = (_current, upload);
        if (before is not null)
            Drop(before);
        return upload.Id;
    }

    /// <summary>Der Nebenordner muss schon da sein.</summary>
    /// <exception cref="RejectedException">Für die ZIP ist nicht genug Platz.</exception>
    internal static void RefuseIfFull(ModuleStorage storage, long size)
    {
        if (new DriveInfo(storage.Staging).AvailableFreeSpace - size < KeepFree)
            throw new RejectedException(
                T($"There is not enough space for this package on the server."), StatusCodes.Status507InsufficientStorage);
    }

    /// <summary>Hängt einen Teil an. Er zählt erst, wenn er ganz da ist.</summary>
    /// <exception cref="WrongOffsetException">Etwa, weil nur die Antwort auf den vorigen verloren ging.</exception>
    public async Task AppendAsync(Guid id, long offset, Stream part, CancellationToken ct)
    {
        var upload = Find(id);
        using var turn = await upload.WaitAsync(ct);
        if (upload.Package is not null || offset != upload.Received || upload.Received == upload.Size)
            throw new WrongOffsetException(upload.Received);

        var allowedBytes = Math.Min(upload.Size - offset, MaxPartBytes);
        long written = 0;
        FileStream file;
        try
        {
            file = new FileStream(upload.File, FileMode.Open, FileAccess.Write);
        }
        catch (FileNotFoundException)
        {
            // Inzwischen verfallen.
            throw RejectedException.NotFound();
        }
        await using (file)
        {
            file.Position = offset;
            var buffer = new byte[81920];
            int read;
            while ((read = await part.ReadAsync(buffer, ct)) > 0)
            {
                if ((written += read) > allowedBytes)
                    throw allowedBytes == MaxPartBytes
                        ? new RejectedException(T($"A part can be at most 20 MB."), StatusCodes.Status413PayloadTooLarge)
                        : new RejectedException(T($"More bytes arrived than announced."));
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        if (written == 0)
            throw new RejectedException(T($"The part is empty."));
        upload.Received += written;
        upload.Expiry!.Change(Lifetime, Timeout.InfiniteTimeSpan);
        Find(id);
    }

    /// <summary>Entpackt und prüft das Paket. Ein zweites Mal kommt dasselbe Ergebnis.</summary>
    /// <exception cref="PackageException">Es ist nicht in Ordnung und verfällt.</exception>
    public async Task<PreparedPackage> CheckAsync(Guid id, CancellationToken ct)
    {
        var upload = Find(id);
        using var turn = await upload.WaitAsync(ct);
        if (upload.Received < upload.Size)
            throw new RejectedException(T($"The package has not fully arrived yet."), StatusCodes.Status409Conflict);
        if (upload.Package is not null)
            return upload.Package;

        PreparedPackage package;
        try
        {
            package = await store.PrepareAsync(upload.File, PackageSource.Upload, NetworkReach.Anywhere, ct);
        }
        catch (PackageException)
        {
            Drop(upload);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Auch die ZIP braucht Platz.
            Drop(upload);
            throw PackageStore.CannotWrite(ex);
        }
        lock (_lock)
            if (_current == upload)
            {
                upload.Package = package;
                upload.Expiry!.Change(Lifetime, Timeout.InfiniteTimeSpan);
                File.Delete(upload.File);
                return package;
            }
        PackageStore.Discard(package);
        throw RejectedException.NotFound();
    }

    /// <exception cref="RejectedException">Es gibt ihn nicht oder nicht mehr.</exception>
    public void Delete(Guid id) => Drop(Find(id));

    /// <returns>Das geprüfte Paket mit genau diesem Inhalt; null, wenn es ein anderes ist oder keines da ist.</returns>
    public PreparedPackage? Find(string moduleId, string content)
    {
        lock (_lock)
            return _current?.Package is { } package && package.Manifest.Id == moduleId && package.Content == content ? package : null;
    }

    /// <summary>Übergibt das Paket einem Auftrag. Lehnt der es ab, bleibt es hier.</summary>
    /// <returns>false, wenn es inzwischen verfallen ist.</returns>
    public bool TryUse(PreparedPackage package, Action<PreparedPackage> start)
    {
        lock (_lock)
        {
            if (_current is not { } upload || upload.Package != package)
                return false;
            start(package);
            upload.Expiry!.Dispose();
            // Die Uhr kann schon abgelaufen sein und auf das Schloss warten.
            upload.Package = null;
            _current = null;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_lock)
            _current?.Expiry!.Dispose();
    }

    private Upload Find(Guid id)
    {
        lock (_lock)
            return _current is { } upload && upload.Id == id ? upload : throw RejectedException.NotFound();
    }

    private void Drop(Upload upload)
    {
        lock (_lock)
        {
            if (_current == upload)
                _current = null;
            upload.Expiry!.Dispose();
            try
            {
                File.Delete(upload.File);
                if (upload.Package is { } package)
                    PackageStore.Discard(package);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Der nächste Start leert den Nebenordner.
            }
        }
    }

    private sealed class Upload(string file, long size)
    {
        private readonly SemaphoreSlim _turn = new(1);

        public Guid Id { get; } = Guid.NewGuid();
        public string File => file;
        public long Size => size;
        public long Received { get; set; }
        public ITimer? Expiry { get; set; }
        public PreparedPackage? Package { get; set; }

        /// <summary>Nacheinander: Nach einer abgerissenen Verbindung schreibt die alte Anfrage vielleicht noch.</summary>
        public async Task<IDisposable> WaitAsync(CancellationToken ct)
        {
            await _turn.WaitAsync(ct);
            return new Turn(_turn);
        }

        private sealed class Turn(SemaphoreSlim turn) : IDisposable
        {
            public void Dispose() => turn.Release();
        }
    }
}
