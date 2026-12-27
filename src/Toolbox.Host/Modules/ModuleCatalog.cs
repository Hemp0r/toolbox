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

    public Text? Error { get; private set; }

    /// <summary>Der Kern kennt die Werkzeuge des Moduls noch nicht. Seine Routen gehen trotzdem schon.</summary>
    public bool Pending { get; set; }

    /// <summary>Warum das Einrichten zuletzt scheiterte. Es wird wiederholt, anders als nach <see cref="Error"/>.</summary>
    public Text? SetupError { get; set; }

    /// <summary>In Modules:Enabled genannt, aber nirgends da. Ein Paket darf diesen Platz einnehmen.</summary>
    public bool Missing { get; init; }

    public bool IsActive => (Module is not null || Installed is not null) && Error is null;

    public void Fail(Text error) => Error = error;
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
                throw new InvalidOperationException($"A module with the ID \"{entry.Id}\" already runs inside Toolbox.");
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
            entries.Add(Failed(id, T($"The module is enabled but not present in any module path."), logger, missing: true));

        foreach (var module in installed)
        {
            if (folders.ContainsKey(module.Id))
            {
                logger.LogError(
                    "Package {ModuleId} is not loaded: a module with this ID already runs inside Toolbox", module.Id);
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
                _logger.LogError(ex, "Module {ModuleId} could not be configured", entry.Id);
                entry.Fail(T($"ConfigureServices failed: {ex.Message}"));
                continue;
            }

            var added = staged.Except(services, ReferenceEqualityComparer.Instance).Cast<ServiceDescriptor>().ToList();

            // Ein Hintergrunddienst läuft am Kern vorbei: stürzt er ab, beendet er den ganzen Host.
            if (added.Any(d => d.ServiceType == typeof(IHostedService)))
            {
                var error = T($"Modules must not register an IHostedService. ICleanupTask is there for recurring work.");
                _logger.LogError("Module {ModuleId} not configured: {Error}", entry.Id, error);
                entry.Fail(error);
                continue;
            }

            var foreign = added.Where(d => !d.IsKeyedService)
                .Select(d => d.ImplementationInstance)
                .OfType<ModuleDbRegistration>()
                .FirstOrDefault(r => r.ModuleId != entry.Id);
            if (foreign is not null)
            {
                var error = T($"{foreign.ContextType.Name} is registered for the module ID \"{foreign.ModuleId}\", but the module is called \"{entry.Id}\".");
                _logger.LogError("Module {ModuleId} not configured: {Error}", entry.Id, error);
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
                unreadable.Add(Failed(path, T($"Module path not readable: {ex.Message}"), logger, ex));
                continue;
            }

            foreach (var folder in subfolders)
            {
                var id = Path.GetFileName(folder);
                if (enabled.Count > 0 && !enabled.Contains(id))
                    continue;

                if (!folders.TryAdd(id, folder))
                    throw new InvalidOperationException(
                        $"Module ID \"{id}\" exists twice: {folders[id]} and {folder}");
            }
        }

        return folders;
    }

    private static ModuleEntry LoadEntry(string id, string folder, ILogger logger)
    {
        if (!ValidId().IsMatch(id))
            return Failed(id, T($"Invalid module ID: allowed are a-z and 0-9, starting with a letter."), logger);
        if (ReservedIds.Contains(id))
            return Failed(id, T($"This module ID is reserved for Toolbox itself."), logger);

        try
        {
            var module = CreateModule(folder);
            if (module.Id != id)
                return Failed(id, T($"The module reports the ID \"{module.Id}\", but the folder is called \"{id}\"."), logger);

            logger.LogInformation("Module {ModuleId} loaded from {Folder}", id, folder);
            return new ModuleEntry { Id = id, Module = module };
        }
        catch (Exception ex)
        {
            return Failed(id, T($"Loading failed: {ex.Message}"), logger, ex);
        }
    }

    private static IModule CreateModule(string folder)
    {
        const string suffix = ".deps.json";
        var depsFiles = Directory.GetFiles(folder, "*" + suffix);
        if (depsFiles.Length != 1)
            throw new InvalidOperationException(
                $"Expected exactly one *{suffix} in the folder, found: {depsFiles.Length}.");

        var assemblyPath = depsFiles[0][..^suffix.Length] + ".dll";
        var assembly = new ModuleLoadContext(assemblyPath).LoadFromAssemblyPath(assemblyPath);

        var types = assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IModule)))
            .ToList();
        if (types.Count != 1)
            throw new InvalidOperationException(
                $"Expected exactly one public IModule class, found: {types.Count}.");

        return (IModule)Activator.CreateInstance(types[0])!;
    }

    private static ModuleEntry Failed(string id, Text error, ILogger logger, Exception? exception = null, bool missing = false)
    {
        logger.LogError(exception, "Module {ModuleId} not loaded: {Error}", id, error);
        var entry = new ModuleEntry { Id = id, Missing = missing };
        entry.Fail(error);
        return entry;
    }

    /// <summary>Ob ein Modul so heißen darf: richtig geschrieben und nicht für den Kern reserviert.</summary>
    public static bool IsValidId(string id) => ValidId().IsMatch(id) && !ReservedIds.Contains(id);

    [GeneratedRegex(@"^[a-z][a-z0-9]*\z")]
    private static partial Regex ValidId();
}
