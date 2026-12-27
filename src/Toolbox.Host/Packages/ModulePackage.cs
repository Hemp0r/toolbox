using System.IO.Compression;

namespace Toolbox.Host.Packages;

/// <param name="UnpackedBytes">Alle Dateien zusammen.</param>
public sealed record PackageLimits(long PackageBytes = 200L << 20, long UnpackedBytes = 1L << 30, int Files = 10_000);

/// <summary>Entpackt Module. Ein Paket kann von jedem kommen, deshalb gilt keine Angabe darin ungeprüft.</summary>
public static class ModulePackage
{
    /// <summary>Entpackt in einen neuen Ordner. Bei einem Fehler bleibt davon nichts übrig.</summary>
    /// <exception cref="PackageException">Das Paket ist nicht in Ordnung.</exception>
    public static async Task<ModuleManifest> UnpackAsync(
        string zipFile, string target, PackageLimits limits, CancellationToken ct)
    {
        if (Path.Exists(target))
            throw new PackageException(T($"\"{target}\" already exists."));
        if (new FileInfo(zipFile).Length > limits.PackageBytes)
            throw new PackageException(T($"The package is larger than {limits.PackageBytes >> 20} MB."));

        PackageWriter.CreateFolder(target);
        try
        {
            await new PackageWriter(target, limits, IsProgram).AddZipAsync(zipFile, ct);
            return await CheckAsync(target, ct);
        }
        catch
        {
            Directory.Delete(target, recursive: true);
            throw;
        }
    }

    /// <summary>Liest nur module.json, ohne zu entpacken und ohne den Rest zu prüfen.</summary>
    /// <exception cref="PackageException">Sie fehlt oder ist nicht in Ordnung.</exception>
    /// <exception cref="InvalidDataException">Es ist keine ZIP-Datei.</exception>
    public static ModuleManifest ReadManifest(string zipFile)
    {
        using var zip = ZipFile.OpenRead(zipFile);
        var entry = zip.GetEntry(ModuleManifest.FileName)
            ?? throw new PackageException(T($"{ModuleManifest.FileName} is missing in the package."));
        using var content = new MemoryStream();
        using (var stream = entry.Open())
            stream.CopyTo(content);
        return ModuleManifest.Parse(content.ToArray());
    }

    private static bool IsProgram(string name) => name.StartsWith(ModuleManifest.ProgramFolder + "/", StringComparison.Ordinal);

    private static async Task<ModuleManifest> CheckAsync(string target, CancellationToken ct)
    {
        var manifest = await ReadManifestAsync(target, ct);
        foreach (var file in new[] { manifest.Run, manifest.Page }.OfType<string>())
            if (!File.Exists(Path.Combine(target, file)))
                throw new PackageException(T($"\"{file}\" is named in {ModuleManifest.FileName} but missing in the package."));
        return manifest;
    }

    private static async Task<ModuleManifest> ReadManifestAsync(string target, CancellationToken ct)
    {
        var file = Path.Combine(target, ModuleManifest.FileName);
        if (!File.Exists(file))
            throw new PackageException(T($"{ModuleManifest.FileName} is missing in the package."));
        return ModuleManifest.Parse(await File.ReadAllBytesAsync(file, ct));
    }

    // Der Name geht in eine Meldung und ins Log.
    internal static string Printable(string name)
        => string.Concat(name.Take(100).Select(c => char.IsControl(c) ? '?' : c));
}
