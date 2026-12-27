using Toolbox.Host.Catalogs;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

/// <param name="Host">Von wo. Die ganze Adresse sagt einem Menschen nicht mehr.</param>
public sealed record DownloadView(string Name, string Host, long Size);

/// <summary>Ein Weg, der ohne Anmeldung erreichbar ist.</summary>
/// <param name="MaxBytes">So viel darf jeder dorthin schicken.</param>
public sealed record PublicWayView(string Method, string Path, int MaxBytes);

/// <summary>Was ein Paket will, bevor es jemand bestätigt.</summary>
/// <param name="Content">Damit bestätigt der Admin genau dieses Paket.</param>
/// <param name="Installed">Die Version, die es ersetzt; null, wenn das Modul noch nicht installiert ist.</param>
/// <param name="NewRights">Davon neu gegenüber dem installierten.</param>
/// <param name="Error">Warum es sich nicht einspielen lässt.</param>
/// <param name="Address">Bei Community, von wo.</param>
/// <param name="TakesOver">Daten von jemand anderem, die es bekäme. Das bestätigt der Admin eigens.</param>
/// <param name="Public">Wege ohne Anmeldung.</param>
/// <param name="NewPublic">Davon neu oder mit höherer Grenze gegenüber dem installierten. Dann steht auch "public" in <paramref name="NewRights"/>.</param>
public sealed record PackagePreview(
    string Id, Text Name, Text Description, string Version, PackageSource Source, string Content, string? Installed,
    IReadOnlyList<string> Rights, IReadOnlyList<DownloadView> Downloads, IReadOnlyList<ModuleRole> Roles,
    IReadOnlyList<string> NewRights, IReadOnlyList<DownloadView> NewDownloads, Text? Error,
    string? Address, TakenData? TakesOver, IReadOnlyList<PublicWayView> Public, IReadOnlyList<PublicWayView> NewPublic);

/// <param name="Version">null, wenn state.json nicht lesbar ist.</param>
/// <param name="Previous">Dahin geht es zurück.</param>
/// <param name="Available">Eine neuere aus dem Image, die nicht von selbst kommt oder noch nicht dran war.</param>
/// <param name="Address">Bei Community, von wo.</param>
/// <param name="HasUpdates">false: Seine Adresse ist nicht mehr eingetragen, oder niemand fragt sie.</param>
public sealed record PackageView(
    Text Name, string? Version, PackageSource Source, string? Previous, PackagePreview? Available,
    IReadOnlyList<string> Rights, IReadOnlyList<ModuleRole> Roles, string? Address, bool HasUpdates);

/// <summary>Was die Seite „Module“ über Pakete zeigt.</summary>
public sealed class PackageViews(
    ModuleStorage storage, ModuleCatalog catalog, PackageStore store, PackageUploads uploads, ModuleInstaller installer,
    ModuleBackups backups, CatalogSources sources)
{
    // Ein Modul kann in seinem Ordner Verknüpfungen anlegen, und ihnen folgt der Kern nie.
    private static readonly EnumerationOptions OwnFiles = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true,
    };

    public Protection Protection => storage.Protection;

    public bool AllowUpload => uploads.Allowed;

    public InstallJob? Job => installer.Job;

    public PackageView Describe(InstalledModule module)
    {
        var current = module.State?.Current;
        return new PackageView(
            module.Name, current?.Version, module.Source, installer.FindPrevious(module),
            FindNews(module) is { } image ? Preview(image) : null,
            module.Manifest?.Rights ?? [], module.Manifest?.Roles ?? [],
            module.Origin.Address, module.Origin.Address is null || sources.Active.Any(source => source.Origin == module.Origin));
    }

    /// <returns>Das Paket im Image, wenn es das installierte ersetzen könnte.</returns>
    internal ImagePackage? FindNews(InstalledModule module)
        => store.Image.FirstOrDefault(package => package.Manifest.Id == module.Id) is { } image && IsNews(image, module) ? image : null;

    /// <summary>Pakete im Image, die noch nicht installiert sind.</summary>
    public IReadOnlyList<PackagePreview> Installable()
        => [.. store.Image.Where(package => catalog.Find(package.Manifest.Id) is null or { Missing: true }).Select(Preview)];

    public PackagePreview Preview(PreparedPackage package) => Preview(package.Manifest, package.Origin, package.Content);

    /// <summary>Entfernte Module, deren Daten noch da sind.</summary>
    public IReadOnlyList<(string Id, long Size)> Leftovers()
    {
        if (!Directory.Exists(storage.Root))
            return [];
        return [.. Directory.GetDirectories(storage.Root).Select(folder => Path.GetFileName(folder)!)
            .Where(installer.HasLeftovers).Order(StringComparer.Ordinal)
            .Select(id => (id, SizeOf(storage.FolderOf(id)) + backups.SizeOf(id)))];
    }

    private PackagePreview Preview(ImagePackage package) => Preview(package.Manifest, PackageOrigin.Image, package.Content);

    private PackagePreview Preview(ModuleManifest manifest, PackageOrigin origin, string content)
    {
        var installed = catalog.Find(manifest.Id)?.Installed;
        return new PackagePreview(
            manifest.Id, manifest.Name, manifest.Description, manifest.Version.ToString(), origin.Source, content,
            installed?.State?.Current?.Version,
            manifest.Rights, Views(manifest.OwnDownloads), manifest.Roles,
            [.. manifest.NewRights(installed?.Manifest)], Views(manifest.NewDownloads(installed?.Manifest)),
            installer.FindRefusal(manifest, origin, content), origin.Address,
            installed is null ? installer.FindTaken(manifest.Id, origin) : null,
            Views(manifest.Public), Views(manifest.NewPublic(installed?.Manifest)));
    }

    private static List<PublicWayView> Views(IEnumerable<PublicRoute> routes)
        => [.. routes.Select(route => new PublicWayView(route.Method, route.Path, route.MaxBytes))];

    private static List<DownloadView> Views(IEnumerable<ModuleDownload> downloads)
        => [.. downloads.Select(download => new DownloadView(download.Name, download.Url.Host, download.Size))];

    /// <summary>Auch dasselbe Paket, wenn das installierte beschädigt ist: Damit lässt es sich reparieren.</summary>
    private static bool IsNews(ImagePackage image, InstalledModule module)
    {
        if (module.State?.Current is not { } current || !PackageOrigin.Image.MayReplace(current.Origin))
            return false;
        var version = Version.Parse(current.Version);
        return image.Manifest.Version > version || image.Manifest.Version == version
            && (module.Manifest is null || current.Source == PackageSource.Image && current.Content != image.Content);
    }

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", OwnFiles).Sum(file => file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Gerade gelöscht.
            return 0;
        }
    }
}
