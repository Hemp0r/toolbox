namespace Toolbox.Host.Packages;

/// <summary>
/// Lädt Programme nach, die ein Modul in seinem Manifest nennt. Es gibt dafür kein Skript des Moduls: Was geladen wird, sieht
/// der Admin vorher, und gelten lässt der Kern nur genau diese Datei.
/// </summary>
public sealed class PackageDownloads(HttpsDownload http)
{
    /// <summary>Neben dem Programm, damit das nächste Update weiß, was schon da ist.</summary>
    private const string HashFile = ".sha256";

    /// <returns>Für welches Programm es auf dieser Architektur keine Datei gibt; null, wenn alles da ist.</returns>
    public static string? FindMissing(IReadOnlyList<ModuleDownload> downloads, string arch)
        => ForLinux(downloads).Select(download => download.Name)
            .Except(ForLinux(downloads).Where(download => download.Arch == arch).Select(download => download.Name)).FirstOrDefault();

    /// <summary>Was ein Programm nur für andere Systeme nennt, geht den Server nichts an.</summary>
    private static IEnumerable<ModuleDownload> ForLinux(IEnumerable<ModuleDownload> downloads)
        => downloads.Where(download => download.Os == ModuleManifest.ServerOs);

    /// <summary>Legt jedes Programm nach bin/&lt;name&gt;/. Bei einem Fehler bleibt von keinem etwas übrig.</summary>
    /// <param name="left">Was nach dem Paket selbst noch an Platz und Dateien erlaubt ist.</param>
    /// <param name="reuse">Das bisherige Paket. Was dort mit derselben Prüfsumme liegt, wird kopiert statt geladen.</param>
    /// <param name="reach">Von wo geladen werden darf.</param>
    /// <exception cref="PackageException">Es ließ sich nicht laden oder ist nicht das, was im Manifest steht.</exception>
    public async Task AddAsync(
        string packageFolder, IReadOnlyList<ModuleDownload> downloads, string arch, PackageLimits left, string? reuse,
        NetworkReach reach, CancellationToken ct)
    {
        if (FindMissing(downloads, arch) is { } missing)
            throw Missing(missing, arch);
        var added = new List<string>();
        foreach (var download in ForLinux(downloads).Where(download => download.Arch == arch))
        {
            var programs = Path.Combine(packageFolder, ModuleManifest.ProgramFolder);
            PackageWriter.CreateFolder(programs);
            if (Directory.GetFileSystemEntries(programs)
                .Any(entry => Path.GetFileName(entry).Equals(download.Name, StringComparison.OrdinalIgnoreCase)))
                throw new PackageException(T($"“{download.Name}” should be downloaded but is already in the package."));

            var target = Path.Combine(programs, download.Name);
            PackageWriter.CreateFolder(target);
            added.Add(target);
            var writer = new PackageWriter(target, left, _ => true);
            writer.Reserve(HashFile);
            try
            {
                if (reuse is null || !await CopyAsync(Path.Combine(reuse, ModuleManifest.ProgramFolder, download.Name), download, writer, ct))
                    await LoadAsync(download, packageFolder + ".download", writer, left, reach, ct);
                await File.WriteAllTextAsync(Path.Combine(target, HashFile), download.Sha256, ct);
            }
            catch (Exception ex)
            {
                foreach (var folder in added)
                    Directory.Delete(folder, recursive: true);
                // Was beim Entpacken auffällt, nennt nur die Datei darin.
                if (ex is PackageException { NamesFile: false } unpacking)
                    throw new PackageException(T($"“{download.Name}”: {unpacking.Explanation}"), ex);
                throw;
            }
            left = left with { UnpackedBytes = left.UnpackedBytes - writer.Bytes, Files = left.Files - writer.Files };
        }
    }

    public static PackageException Missing(string name, string arch) => new(T($"“{name}” is not available for {arch}."));

    /// <returns>false, wenn dort etwas anderes liegt oder jemand daran war.</returns>
    private static async Task<bool> CopyAsync(string from, ModuleDownload download, PackageWriter writer, CancellationToken ct)
    {
        var hash = Path.Combine(from, HashFile);
        if (!File.Exists(hash) || await File.ReadAllTextAsync(hash, ct) != download.Sha256
            || new DirectoryInfo(from).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(entry => entry.LinkTarget is not null))
            return false;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(file => file != hash))
        {
            await using var content = File.OpenRead(file);
            await writer.AddFileAsync(Path.GetRelativePath(from, file).Replace(Path.DirectorySeparatorChar, '/'), content, ct);
        }
        return true;
    }

    private async Task LoadAsync(
        ModuleDownload download, string temporary, PackageWriter writer, PackageLimits left, NetworkReach reach, CancellationToken ct)
    {
        try
        {
            await http.FetchAsync(download.Name, download.Url, download.Sha256, download.Size, temporary, reach, ct);
            // Nach der Adresse im Manifest, denn nur die hat der Admin gesehen.
            var path = download.Url.AbsolutePath;
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await writer.AddZipAsync(temporary, ct);
            }
            else if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            {
                await TarArchive.UnpackAsync(temporary, writer, left, ct);
            }
            else
            {
                await using var content = File.OpenRead(temporary);
                await writer.AddFileAsync(download.Name, content, ct);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
