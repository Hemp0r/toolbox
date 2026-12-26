using System.IO.Compression;

namespace Toolbox.Host.Packages;

/// <param name="UnpackedBytes">Alle Dateien zusammen.</param>
public sealed record PackageLimits(long PackageBytes = 200L << 20, long UnpackedBytes = 1L << 30, int Files = 10_000);

/// <summary>Entpackt Module. Ein Paket kann von jedem kommen, deshalb gilt keine Angabe darin ungeprüft.</summary>
public static class ModulePackage
{
    private const UnixFileMode Readable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const UnixFileMode Executable =
        Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>Entpackt in einen neuen Ordner. Bei einem Fehler bleibt davon nichts übrig.</summary>
    /// <exception cref="PackageException">Das Paket ist nicht in Ordnung.</exception>
    public static async Task<ModuleManifest> UnpackAsync(
        string zipFile, string target, PackageLimits limits, CancellationToken ct)
    {
        if (Path.Exists(target))
            throw new PackageException($"\"{target}\" gibt es schon.");
        if (new FileInfo(zipFile).Length > limits.PackageBytes)
            throw new PackageException($"Das Paket ist größer als {limits.PackageBytes >> 20} MB.");

        CreateFolder(target);
        try
        {
            await using var zip = await ZipFile.OpenReadAsync(zipFile, ct);
            await UnpackAsync(zip, target, limits, ct);
            return await CheckAsync(target, ct);
        }
        catch (Exception ex)
        {
            Directory.Delete(target, recursive: true);
            if (ex is InvalidDataException)
                throw new PackageException("Das Paket ist keine lesbare ZIP-Datei.", ex);
            throw;
        }
    }

    private static async Task UnpackAsync(ZipArchive zip, string target, PackageLimits limits, CancellationToken ct)
    {
        if (zip.Entries.Count > limits.Files)
            throw new PackageException($"Das Paket hat mehr als {limits.Files} Dateien.");

        // Ohne Groß und Klein, sonst entschiede das Dateisystem, welche der beiden Dateien gewinnt.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var left = limits.UnpackedBytes;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            var isFolder = name.EndsWith('/');
            if (!PackagePath.IsValid(isFolder ? name[..^1] : name))
                throw new PackageException($"Der Pfad \"{Printable(name)}\" im Paket ist nicht erlaubt.");
            // Die Art der Datei unter Unix; 0 schreiben Programme unter Windows.
            if (((entry.ExternalAttributes >> 16) & 0xF000) is not (0 or 0x8000 or 0x4000))
                throw new PackageException($"\"{Printable(name)}\" ist keine normale Datei, sondern etwa eine Verknüpfung.");

            var clash = !isFolder && (!files.Add(name) || folders.Contains(name));
            for (var slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
            {
                folders.Add(name[..slash]);
                clash |= files.Contains(name[..slash]);
            }
            if (clash)
                throw new PackageException($"\"{Printable(name)}\" ist im Paket doppelt.");

            var path = Path.Combine(target, name);
            if (isFolder)
            {
                CreateFolder(path);
                continue;
            }

            CreateFolder(Path.GetDirectoryName(path)!);
            left -= await UnpackAsync(entry, path, left, ct);
        }
    }

    /// <returns>Wie viele Bytes herauskamen. Die Angabe im Paket kann falsch sein.</returns>
    private static async Task<long> UnpackAsync(ZipArchiveEntry entry, string path, long max, CancellationToken ct)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        var executable = entry.FullName.StartsWith(ModuleManifest.ProgramFolder + "/", StringComparison.Ordinal);
        long total = 0;
        await using (var source = await entry.OpenAsync(ct))
        await using (var file = new FileStream(path, options))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > max)
                    throw new PackageException("Das Paket ist entpackt zu groß.");
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, executable ? Executable : Readable);
        return total;
    }

    private static async Task<ModuleManifest> CheckAsync(string target, CancellationToken ct)
    {
        var manifest = await ReadManifestAsync(target, ct);
        foreach (var file in new[] { manifest.Run, manifest.Page }.OfType<string>())
            if (!File.Exists(Path.Combine(target, file)))
                throw new PackageException($"\"{file}\" steht in {ModuleManifest.FileName}, fehlt aber im Paket.");
        return manifest;
    }

    private static async Task<ModuleManifest> ReadManifestAsync(string target, CancellationToken ct)
    {
        var file = Path.Combine(target, ModuleManifest.FileName);
        if (!File.Exists(file))
            throw new PackageException($"Im Paket fehlt {ModuleManifest.FileName}.");
        return ModuleManifest.Parse(await File.ReadAllBytesAsync(file, ct));
    }

    private static void CreateFolder(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, Executable);
    }

    // Der Name geht in eine Meldung und ins Log.
    private static string Printable(string name)
        => string.Concat(name.Take(100).Select(c => char.IsControl(c) ? '?' : c));
}
