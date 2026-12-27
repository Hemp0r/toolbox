using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="Package">Geprüft und bereit; null, solange es lädt oder nach einem Fehler.</param>
public sealed record LoadedPackage(CatalogSource Source, string Id, CatalogVersion Entry, long Received, Text? Error, PreparedPackage? Package);

/// <summary>
/// Lädt ein Paket aus einer Quelle, damit der Admin es vor dem Installieren ansehen kann. Immer nur eines zugleich, wie beim
/// Hochladen. Einen Neustart überlebt keines.
/// </summary>
public sealed class CatalogPackages(
    PackageStore store, ModuleStorage storage, HttpsDownload http, CatalogSources sources, TimeProvider time,
    ILogger<CatalogPackages> logger) : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private Slot? _current;
    private bool _listening;

    public LoadedPackage? Current
    {
        get
        {
            lock (_lock)
                return _current is { } slot
                    ? new LoadedPackage(slot.Source, slot.Id, slot.Entry, Interlocked.Read(ref slot.Received), slot.Error, slot.Package) : null;
        }
    }

    /// <summary>Beginnt zu laden. Ein anderes Paket verfällt, dasselbe lädt oder liegt schon bereit.</summary>
    /// <exception cref="RejectedException">Es ist nicht genug Platz, oder die Quelle ist nicht mehr eingetragen.</exception>
    public void Load(CatalogSource source, string id, CatalogVersion entry)
    {
        Slot slot;
        lock (_lock)
        {
            if (!_listening)
            {
                sources.Removed += DropFrom;
                _listening = true;
            }
            // Erst danach: Wird sie jetzt entfernt, räumt DropFrom gleich wieder auf.
            if (!sources.Active.Contains(source))
                throw NotOffered();
            if (_current is { Error: null } same && same.Source == source && same.Id == id && same.Entry == entry)
                return;
            var file = storage.NewStagingPath();
            PackageUploads.RefuseIfFull(storage, entry.Size);
            DropCurrent();
            _current = slot = new Slot(source, id, entry, file);
        }
        _ = Task.Run(() => LoadAsync(slot), CancellationToken.None);
    }

    /// <summary>Bricht das Laden ab oder verwirft das Paket. Ist inzwischen ein anderes da, tut es nichts.</summary>
    public void Drop(string id, Version version, string? address)
    {
        lock (_lock)
            if (_current is { } slot && slot.Id == id && slot.Entry.Version == version && slot.Source.Origin.Address == address)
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
            // Auch wenn sie inzwischen niemand mehr fragt, gilt sie nicht mehr.
            if (_current is not { } slot || slot.Package != package || !sources.Active.Contains(slot.Source))
                return false;
            start(package);
            // Ab hier gehört es dem Auftrag.
            slot.Package = null;
            DropCurrent();
            return true;
        }
    }

    public void Dispose()
    {
        lock (_lock)
            DropCurrent();
    }

    private async Task LoadAsync(Slot slot)
    {
        Languages.UseEnglish();
        PreparedPackage? package = null;
        Text? error = null;
        try
        {
            var entry = slot.Entry;
            await http.FetchAsync(
                slot.Id, entry.Url, entry.Sha256, entry.Size, slot.File, slot.Source.Reach, slot.Stopping, bytes => Interlocked.Exchange(ref slot.Received, bytes));
            package = await store.PrepareAsync(slot.File, slot.Source.Origin, slot.Source.Reach, slot.Stopping);
            error = FindDifference(slot.Id, entry, package.Manifest);
        }
        catch (Exception) when (slot.Stopping.IsCancellationRequested)
        {
            // Verworfen.
        }
        catch (PackageException ex)
        {
            error = Text.From(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = PackageStore.CannotWrite(ex).Explanation;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not download module {ModuleId} from {Address}", slot.Id, slot.Source.Origin.Address ?? "the catalog");
            error = T($"The package could not be downloaded. The log states the reason.");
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
    private static Text? FindDifference(string id, CatalogVersion entry, ModuleManifest manifest)
    {
        (Text? Field, Text Listed, Text Found) difference =
            manifest.Id != id ? (T($"the ID"), Same(id), Same(manifest.Id))
            : manifest.Version != entry.Version ? (T($"the version"), Same($"{entry.Version}"), Same($"{manifest.Version}"))
            : manifest.Contract != entry.Contract ? (T($"the contract"), Same($"{entry.Contract}"), Same($"{manifest.Contract}"))
            : manifest.Arch != entry.Arch ? (T($"the architecture"), Arch(entry.Arch), Arch(manifest.Arch))
            : (null, Same(""), Same(""));
        return difference.Field is null ? null
            : T($"The package does not match its entry in the catalog: for {difference.Field}, the entry says “{difference.Listed}” and the package “{difference.Found}”.");

        static Text Same(string text) => Text.Verbatim(text);

        static Text Arch(string? arch) => arch is null ? T($"all") : Same(arch);
    }

    /// <summary>Etwa, weil die Seite schon länger offen ist.</summary>
    public static RejectedException NotOffered()
        => new(T($"This version is no longer offered. Reload the page."), StatusCodes.Status409Conflict);

    private void DropFrom(CatalogSource source)
    {
        lock (_lock)
            if (_current?.Source == source)
                DropCurrent();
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

        public Slot(CatalogSource source, string id, CatalogVersion entry, string file)
        {
            (Source, Id, Entry, File) = (source, id, entry, file);
            Stopping = _stop.Token;
        }

        public CatalogSource Source { get; }
        public string Id { get; }
        public CatalogVersion Entry { get; }
        public string File { get; }
        public CancellationToken Stopping { get; }
        public Text? Error { get; set; }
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
