using System.Text.RegularExpressions;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Modules;

public sealed class ModuleEntry
{
    public required string Id { get; init; }

    /// <summary>Gesetzt, wenn das Modul im Kern läuft.</summary>
    public IModule? Module { get; init; }

    /// <summary>Gesetzt, wenn das Modul als Paket installiert ist und im eigenen Prozess läuft.</summary>
    public InstalledModule? Installed { get; init; }

    public string? Error { get; private set; }

    /// <summary>Der Kern kennt die Werkzeuge des Moduls noch nicht. Seine Routen gehen trotzdem schon.</summary>
    public bool Pending { get; set; }

    /// <summary>Warum das Einrichten zuletzt scheiterte. Es wird wiederholt, anders als nach <see cref="Error"/>.</summary>
    public string? SetupError { get; set; }

    /// <summary>In Modules:Enabled genannt, aber nirgends da. Ein Paket darf diesen Platz einnehmen.</summary>
    public bool Missing { get; init; }

    public bool IsActive => (Module is not null || Installed is not null) && Error is null;

    public void Fail(string error) => Error = error;
}

/// <summary>Alle Module, auch die fehlgeschlagenen. Die im Kern stehen seit dem Start fest, installierte kommen und gehen.</summary>
public sealed partial class ModuleCatalog
{
    private static readonly string[] ReservedIds = ["me", "modules", "tokens", "connect", "share", "core"];

    private readonly ILogger _logger;
    private readonly Dictionary<ServiceDescriptor, ModuleEntry> _owners = new(ReferenceEqualityComparer.Instance);
    private readonly Lock _changing = new();

    // Wird ersetzt, nie geändert: Zugleich lesen es Anfragen.
    private volatile IReadOnlyList<ModuleEntry> _entries;

    private ModuleCatalog(IReadOnlyList<ModuleEntry> entries, ILogger logger)
    {
        _entries = entries;
        _logger = logger;
    }

    /// <summary>Der Stand von jetzt, er ändert sich nicht mehr.</summary>
    public IReadOnlyList<ModuleEntry> Entries => _entries;

    public ModuleEntry? Find(string id) => _entries.FirstOrDefault(entry => entry.Id == id);

    /// <summary>Nimmt ein installiertes Modul auf oder ersetzt es.</summary>
    /// <exception cref="InvalidOperationException">Ein Modul im Kern heißt schon so.</exception>
    public void Set(ModuleEntry entry)
    {
        lock (_changing)
        {
            if (Find(entry.Id) is { Installed: null, Missing: false })
                throw new InvalidOperationException($"Ein Modul mit der ID \"{entry.Id}\" läuft schon im Kern.");
            _entries = [.. _entries.Where(e => e.Id != entry.Id), entry];
        }
    }

    public void Remove(string id)
    {
        lock (_changing)
            _entries = [.. _entries.Where(entry => entry.Id != id || entry.Installed is null)];
    }

    /// <param name="paths">Ordner, deren Unterordner je ein Modul enthalten.</param>
    /// <param name="enabled">IDs der Module, die im Kern laufen sollen; leer bedeutet alle. Pakete betrifft das nicht.</param>
    /// <param name="installed">Module im eigenen Prozess.</param>
    public static ModuleCatalog Load(
        IReadOnlyList<string> paths, IReadOnlyList<string> enabled, IReadOnlyList<InstalledModule> installed, ILogger logger)
    {
        var entries = new List<ModuleEntry>();
        var folders = FindFolders(paths, enabled, entries, logger);
        entries.AddRange(folders.Select(folder => LoadEntry(folder.Key, folder.Value, logger)));

        foreach (var id in enabled.Distinct()
            .Where(id => !folders.ContainsKey(id) && installed.All(module => module.Id != id)))
            entries.Add(Failed(id, "Modul ist aktiviert, aber in keinem Modulpfad vorhanden.", logger, missing: true));

        foreach (var module in installed)
        {
            if (folders.ContainsKey(module.Id))
            {
                logger.LogError(
                    "Das Paket {ModuleId} wird nicht geladen: Ein Modul mit dieser ID läuft schon im Kern", module.Id);
                continue;
            }
            var entry = new ModuleEntry { Id = module.Id, Installed = module };
            if (module.Error is { } error)
                entry.Fail(error);
            entries.Add(entry);
        }

        return new ModuleCatalog(entries, logger);
    }

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        foreach (var entry in Entries.Where(e => e is { IsActive: true, Module: not null }))
        {
            // Auf einer Kopie, damit ein Fehler nichts hinterlässt und TryAdd die Registrierungen des Kerns sieht.
            IServiceCollection staged = new ServiceCollection();
            foreach (var descriptor in services)
                staged.Add(descriptor);

            try
            {
                entry.Module!.ConfigureServices(staged, config);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Modul {ModuleId} konnte nicht konfiguriert werden", entry.Id);
                entry.Fail($"ConfigureServices fehlgeschlagen: {ex.Message}");
                continue;
            }

            var added = staged.Except(services, ReferenceEqualityComparer.Instance).Cast<ServiceDescriptor>().ToList();

            // Ein Hintergrunddienst läuft am Kern vorbei: stürzt er ab, beendet er den ganzen Host.
            if (added.Any(d => d.ServiceType == typeof(IHostedService)))
            {
                const string error = "Module dürfen keinen IHostedService registrieren. "
                    + "Für regelmäßige Arbeit gibt es ICleanupTask.";
                _logger.LogError("Modul {ModuleId} nicht konfiguriert: {Error}", entry.Id, error);
                entry.Fail(error);
                continue;
            }

            var foreign = added.Where(d => !d.IsKeyedService)
                .Select(d => d.ImplementationInstance)
                .OfType<ModuleDbRegistration>()
                .FirstOrDefault(r => r.ModuleId != entry.Id);
            if (foreign is not null)
            {
                var error = $"{foreign.ContextType.Name} ist für die Modul-ID \"{foreign.ModuleId}\" registriert, "
                    + $"das Modul heißt \"{entry.Id}\".";
                _logger.LogError("Modul {ModuleId} nicht konfiguriert: {Error}", entry.Id, error);
                entry.Fail(error);
                continue;
            }

            foreach (var descriptor in added)
                _owners[descriptor] = entry;

            services.Clear();
            foreach (var descriptor in staged)
                services.Add(descriptor);
        }
    }

    /// <returns>Das Modul, das diese Registrierung eingetragen hat; null für den Kern.</returns>
    public ModuleEntry? OwnerOf(ServiceDescriptor registration) => _owners.GetValueOrDefault(registration);

    private static SortedDictionary<string, string> FindFolders(
        IReadOnlyList<string> paths, IReadOnlyList<string> enabled, List<ModuleEntry> unreadable, ILogger logger)
    {
        var folders = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var path in paths.Select(Path.GetFullPath).Distinct())
        {
            string[] subfolders;
            try
            {
                subfolders = Directory.GetDirectories(path);
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(Failed(path, $"Modulpfad nicht lesbar: {ex.Message}", logger, ex));
                continue;
            }

            foreach (var folder in subfolders)
            {
                var id = Path.GetFileName(folder);
                if (enabled.Count > 0 && !enabled.Contains(id))
                    continue;

                if (!folders.TryAdd(id, folder))
                    throw new InvalidOperationException(
                        $"Modul-ID \"{id}\" ist doppelt vorhanden: {folders[id]} und {folder}");
            }
        }

        return folders;
    }

    private static ModuleEntry LoadEntry(string id, string folder, ILogger logger)
    {
        if (!ValidId().IsMatch(id))
            return Failed(id, "Ungültige Modul-ID: erlaubt sind a-z und 0-9, beginnend mit einem Buchstaben.", logger);
        if (ReservedIds.Contains(id))
            return Failed(id, "Diese Modul-ID ist für den Kern reserviert.", logger);

        try
        {
            var module = CreateModule(folder);
            if (module.Id != id)
                return Failed(id, $"Modul meldet die ID \"{module.Id}\", der Ordner heißt \"{id}\".", logger);

            logger.LogInformation("Modul {ModuleId} geladen aus {Folder}", id, folder);
            return new ModuleEntry { Id = id, Module = module };
        }
        catch (Exception ex)
        {
            return Failed(id, $"Laden fehlgeschlagen: {ex.Message}", logger, ex);
        }
    }

    private static IModule CreateModule(string folder)
    {
        const string suffix = ".deps.json";
        var depsFiles = Directory.GetFiles(folder, "*" + suffix);
        if (depsFiles.Length != 1)
            throw new InvalidOperationException(
                $"Erwartet genau eine *{suffix} im Ordner, gefunden: {depsFiles.Length}.");

        var assemblyPath = depsFiles[0][..^suffix.Length] + ".dll";
        var assembly = new ModuleLoadContext(assemblyPath).LoadFromAssemblyPath(assemblyPath);

        var types = assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IModule)))
            .ToList();
        if (types.Count != 1)
            throw new InvalidOperationException(
                $"Erwartet genau eine öffentliche IModule-Klasse, gefunden: {types.Count}.");

        return (IModule)Activator.CreateInstance(types[0])!;
    }

    private static ModuleEntry Failed(string id, string error, ILogger logger, Exception? exception = null, bool missing = false)
    {
        logger.LogError(exception, "Modul {ModuleId} nicht geladen: {Error}", id, error);
        var entry = new ModuleEntry { Id = id, Missing = missing };
        entry.Fail(error);
        return entry;
    }

    /// <summary>Ob ein Modul so heißen darf: richtig geschrieben und nicht für den Kern reserviert.</summary>
    public static bool IsValidId(string id) => ValidId().IsMatch(id) && !ReservedIds.Contains(id);

    [GeneratedRegex(@"^[a-z][a-z0-9]*\z")]
    private static partial Regex ValidId();
}
