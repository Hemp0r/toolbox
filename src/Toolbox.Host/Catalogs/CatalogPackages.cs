using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="Package">Geprüft und bereit; null, solange es lädt oder nach einem Fehler.</param>
public sealed record LoadedPackage(string Id, CatalogVersion Entry, long Received, string? Error, PreparedPackage? Package);

/// <summary>
/// Lädt ein Paket aus dem Katalog, damit der Admin es vor dem Installieren ansehen kann. Immer nur eines zugleich, wie beim
/// Hochladen. Einen Neustart überlebt keines.
/// </summary>
public sealed class CatalogPackages(
    PackageStore store, ModuleStorage storage, HttpsDownload http, TimeProvider time, ILogger<CatalogPackages> logger) : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private Slot? _current;

    public LoadedPackage? Current
    {
        get
        {
            lock (_lock)
                return _current is { } slot
                    ? new LoadedPackage(slot.Id, slot.Entry, Interlocked.Read(ref slot.Received), slot.Error, slot.Package) : null;
        }
    }

    /// <summary>Beginnt zu laden. Ein anderes Paket verfällt, dasselbe lädt oder liegt schon bereit.</summary>
    /// <exception cref="RejectedException">Es ist nicht genug Platz.</exception>
    public void Load(string id, CatalogVersion entry)
    {
        Slot slot;
        lock (_lock)
        {
            if (_current is { Error: null } same && same.Id == id && same.Entry == entry)
                return;
            var file = storage.NewStagingPath();
            PackageUploads.RefuseIfFull(storage, entry.Size);
            DropCurrent();
            _current = slot = new Slot(id, entry, file);
        }
        _ = Task.Run(() => LoadAsync(slot), CancellationToken.None);
    }

    /// <summary>Bricht das Laden ab oder verwirft das Paket. Ist keines da, tut es nichts.</summary>
    public void Drop()
    {
        lock (_lock)
            DropCurrent();
    }

    /// <returns>Das geprüfte Paket mit genau diesem Inhalt; null, wenn es ein anderes ist oder keines da ist.</returns>
    public PreparedPackage? Find(string moduleId, string content)
    {
        lock (_lock)
            return _current?.Package is { } package && package.Manifest.Id == moduleId && package.Content == content ? package : null;
    }

    /// <inheritdoc cref="PackageUploads.TryUse"/>
    public bool TryUse(PreparedPackage package, Action<PreparedPackage> start)
    {
        lock (_lock)
        {
            if (_current is not { } slot || slot.Package != package)
                return false;
            start(package);
            // Ab hier gehört es dem Auftrag.
            slot.Package = null;
            DropCurrent();
            return true;
        }
    }

    public void Dispose() => Drop();

    private async Task LoadAsync(Slot slot)
    {
        PreparedPackage? package = null;
        string? error = null;
        try
        {
            var entry = slot.Entry;
            await http.FetchAsync(
                slot.Id, entry.Url, entry.Sha256, entry.Size, slot.File, slot.Stopping, bytes => Interlocked.Exchange(ref slot.Received, bytes));
            package = await store.PrepareAsync(slot.File, PackageSource.Catalog, slot.Stopping);
            error = FindDifference(slot.Id, entry, package.Manifest);
        }
        catch (Exception) when (slot.Stopping.IsCancellationRequested)
        {
            // Verworfen.
        }
        catch (PackageException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = PackageStore.CannotWrite(ex).Message;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Modul {ModuleId} aus dem Katalog ließ sich nicht laden", slot.Id);
            error = "Das Paket ließ sich nicht laden, der Grund steht im Log.";
        }

        Delete(() => File.Delete(slot.File));
        lock (_lock)
            if (_current == slot)
            {
                slot.Error = error;
                slot.Package = error is null ? package : null;
                slot.Expiry = time.CreateTimer(_ => Expire(slot), null, Lifetime, Timeout.InfiniteTimeSpan);
                if (error is null)
                    return;
            }
        if (package is not null)
            Delete(() => PackageStore.Discard(package));
    }

    /// <summary>Der Admin hat den Eintrag gelesen, und nach ihm wählte der Kern diese Version aus.</summary>
    private static string? FindDifference(string id, CatalogVersion entry, ModuleManifest manifest)
    {
        var (field, listed, found) =
            manifest.Id != id ? ("die ID", id, manifest.Id)
            : manifest.Version != entry.Version ? ("die Version", entry.Version.ToString(), manifest.Version.ToString())
            : manifest.Contract != entry.Contract ? ("den Vertrag", entry.Contract.ToString(), manifest.Contract.ToString())
            : manifest.Arch != entry.Arch ? ("die Architektur", entry.Arch ?? "alle", manifest.Arch ?? "alle")
            : (null, "", "");
        return field is null ? null
            : $"Das Paket passt nicht zum Eintrag im Katalog: Dort steht für {field} „{listed}“, im Paket „{found}“.";
    }

    private void Expire(Slot slot)
    {
        lock (_lock)
            if (_current == slot)
                DropCurrent();
    }

    // Nur mit dem Schloss.
    private void DropCurrent()
    {
        if (_current is not { } slot)
            return;
        _current = null;
        slot.Expiry?.Dispose();
        slot.Stop();
        if (slot.Package is { } package)
            Delete(() => PackageStore.Discard(package));
    }

    private static void Delete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Der nächste Start leert den Nebenordner.
        }
    }

    private sealed class Slot
    {
        private readonly CancellationTokenSource _stop = new();

        public Slot(string id, CatalogVersion entry, string file)
        {
            (Id, Entry, File) = (id, entry, file);
            Stopping = _stop.Token;
        }

        public string Id { get; }
        public CatalogVersion Entry { get; }
        public string File { get; }
        public CancellationToken Stopping { get; }
        public string? Error { get; set; }
        public PreparedPackage? Package { get; set; }
        public ITimer? Expiry { get; set; }

        public long Received;

        public void Stop()
        {
            _stop.Cancel();
            _stop.Dispose();
        }
    }
}
