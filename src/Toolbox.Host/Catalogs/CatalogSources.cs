using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <summary>Der Katalog der Toolbox und die Adressen fremder Repositories, die Admins eingetragen haben.</summary>
/// <param name="toolbox">Wo die Liste des Katalogs liegt; null: ausgeschaltet.</param>
/// <param name="allowCommunity">
/// Voreingestellt aus: Wer eine Admin-Sitzung erbeutet, könnte sonst mit einer eigenen Adresse eigenen Code einspielen.
/// </param>
public sealed class CatalogSources(
    Uri? toolbox, bool allowCommunity, ModuleStorage storage, HttpsDownload http, TimeProvider time, ILoggerFactory logging) : IDisposable
{
    private const string FileName = "quellen.json";
    private const int MaxAddresses = 20;

    private readonly ILogger _logger = logging.CreateLogger<CatalogSources>();
    private readonly string _folder = Path.Combine(storage.Root, ".katalog");
    private readonly Lock _changing = new();
    // Wird nur ganz ersetzt, damit Lesen kein Schloss braucht.
    private volatile IReadOnlyList<CatalogSource>? _community;
    private volatile Text? _error;
    // Einträge, die der Kern nicht versteht. Er schreibt sie wieder mit, sonst gingen Tippfehler von Hand verloren.
    private readonly List<JsonElement> _notUnderstood = [];

    /// <summary>Danach gibt es diese Quelle nicht mehr.</summary>
    public event Action<CatalogSource>? Removed;

    public bool AllowCommunity => allowCommunity;

    /// <summary>null: ausgeschaltet.</summary>
    public CatalogSource? Toolbox { get; } = toolbox is null ? null : new CatalogSource(
        // Diese Adresse legt der Betreiber fest, also darf sie auch im Heimnetz liegen.
        PackageOrigin.Catalog, toolbox, Path.Combine(storage.Root, ".katalog", "liste.json"), NetworkReach.InternetAnd(toolbox), http, time,
        logging.CreateLogger<CatalogSource>());

    /// <summary>Was der Kern fragt: der Katalog, und die Adressen nur, wenn der Betreiber sie erlaubt.</summary>
    public IReadOnlyList<CatalogSource> Active
        => [.. Toolbox is { } own ? [own] : Array.Empty<CatalogSource>(), .. allowCommunity ? Community : []];

    /// <summary>Alle eingetragenen, auch wenn sie gerade niemand fragt.</summary>
    public IReadOnlyList<CatalogSource> Community
    {
        get
        {
            if (_community is { } known)
                return known;
            lock (_changing)
                return _community ??= Load();
        }
    }

    public IReadOnlyList<string> Addresses => [.. Community.Select(source => source.Origin.Address!)];

    /// <summary>Warum sich die Adressen nicht lesen lassen. Dann ändert der Kern die Datei auch nicht.</summary>
    public Text? Error
    {
        get
        {
            _ = Community;
            return _error;
        }
    }

    /// <summary>Holt die Liste und trägt die Adresse nur ein, wenn sie sich lesen ließ.</summary>
    /// <exception cref="RejectedException">Mit dem Grund für den Admin.</exception>
    public async Task<CatalogSource> AddAsync(string? input, JobOwner by, CancellationToken ct)
    {
        if (!allowCommunity)
            throw new RejectedException(
                T($"Modules from other repositories can be enabled by the operator with {"Modules__AllowCommunity=true"}."),
                StatusCodes.Status403Forbidden);
        var address = RepositoryAddress.Parse(input);
        RefuseIfKnownOrFull(address);

        var source = Create(address, atHome: false);
        try
        {
            await source.RefreshAsync(ct);
            // Nur der eingetragene Server selbst darf im Heimnetz liegen, nicht das Ziel einer Weiterleitung.
            if (source.RefusedAtHome is { } refused && NetworkReach.HostOf(refused) == NetworkReach.HostOf(address.List))
            {
                source.Dispose();
                source = Create(address, atHome: true);
                await source.RefreshAsync(ct);
            }
            if (source.State.Error is { } error)
                throw new RejectedException(error);
            lock (_changing)
            {
                // Inzwischen kann ein anderer Admin schneller gewesen sein.
                RefuseIfKnownOrFull(address);
                Save([.. Community, source]);
                source.Keep();
            }
        }
        catch
        {
            source.Dispose();
            throw;
        }
        _logger.LogInformation("Source {Address} added by {UserName} ({UserId})", address.Text, by.Name, by.Id);
        return source;
    }

    /// <summary>Module von dort laufen weiter, bekommen aber keine Updates mehr. Geht auch, wenn fremde Adressen aus sind.</summary>
    /// <exception cref="RejectedException">Die Adresse ist nicht eingetragen oder ließ sich nicht entfernen.</exception>
    public void Remove(string? address, JobOwner by)
    {
        CatalogSource source;
        lock (_changing)
        {
            RefuseIfUnreadable();
            source = Community.FirstOrDefault(known => known.Origin.Address == address) ?? throw RejectedException.NotFound();
            Save([.. Community.Where(other => other != source)]);
            source.Forget();
        }
        _logger.LogInformation("Source {Address} removed by {UserName} ({UserId})", address, by.Name, by.Id);
        Removed?.Invoke(source);
    }

    /// <summary>Fragt alle gleichzeitig. Was scheitert, steht bei der Quelle.</summary>
    public Task RefreshAsync(CancellationToken ct) => Task.WhenAll(Active.Select(source => source.RefreshAsync(ct)));

    public void Dispose()
    {
        Toolbox?.Dispose();
        foreach (var source in _community ?? [])
            source.Dispose();
    }

    private void RefuseIfUnreadable()
    {
        if (Error is { } error)
            throw new RejectedException(error, StatusCodes.Status409Conflict);
    }

    private void RefuseIfKnownOrFull(RepositoryAddress address)
    {
        RefuseIfUnreadable();
        if (Addresses.Contains(address.Text))
            throw new RejectedException(T($"This address is already in the list."), StatusCodes.Status409Conflict);
        if (Community.Count >= MaxAddresses)
            throw new RejectedException(T($"More than {MaxAddresses} addresses are not possible."), StatusCodes.Status409Conflict);
    }

    private CatalogSource Create(RepositoryAddress address, bool atHome) => new(
        new PackageOrigin(PackageSource.Community, address.Text), address.List,
        Path.Combine(_folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address.Text))) + ".json"),
        atHome ? NetworkReach.InternetAnd(address.List) : NetworkReach.Internet, http, time,
        logging.CreateLogger<CatalogSource>(), atHome, kept: false);

    // Nur mit dem Schloss.
    private List<CatalogSource> Load()
    {
        var file = Path.Combine(_folder, FileName);
        var found = new List<CatalogSource>();
        try
        {
            if (!File.Exists(file))
                return found;
            using var content = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (var entry in content.RootElement.GetProperty("sources").EnumerateArray())
                if (Read(entry) is { } source)
                {
                    if (found.Any(known => known.Origin == source.Origin))
                    {
                        _logger.LogWarning("{File} contains {Address} twice", file, source.Origin.Address);
                        continue;
                    }
                    source.Keep();
                    found.Add(source);
                }
                else
                {
                    _notUnderstood.Add(entry.Clone());
                    _logger.LogWarning("An entry in {File} is not valid and is left out: {Entry}", file, entry.GetRawText());
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            _logger.LogError(ex, "{File} is not readable, modules from other repositories get no updates", file);
            _error = T($"{file} is not readable. Repair or delete it and restart Toolbox.");
            return [];
        }
        return found;
    }

    private CatalogSource? Read(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("address", out var text) || text.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return Create(RepositoryAddress.Parse(text.GetString()), entry.TryGetProperty("home", out var home) && home.ValueKind == JsonValueKind.True);
        }
        catch (RejectedException)
        {
            return null;
        }
    }

    // Nur mit dem Schloss. Ganz oder gar nicht, wie state.json.
    private void Save(IReadOnlyList<CatalogSource> sources)
    {
        var file = Path.Combine(_folder, FileName);
        try
        {
            Directory.CreateDirectory(_folder);
            using (var stream = File.Create(file + ".tmp"))
            {
                JsonSerializer.Serialize(
                    stream, new
                    {
                        sources = sources.Select(source => (object)new { address = source.Origin.Address, home = source.AtHome })
                            .Concat(_notUnderstood.Select(entry => (object)entry)),
                    });
                stream.Flush(flushToDisk: true);
            }
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "{File} cannot be written", file);
            throw new RejectedException(
                T($"The change could not be saved on the server: {ex.Message}"), StatusCodes.Status500InternalServerError);
        }
        _community = sources;
    }
}
