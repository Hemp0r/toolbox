using Toolbox.Abstractions;

namespace Toolbox.Host.Packages;

/// <summary>Geprüft und entpackt, aber noch nicht installiert.</summary>
/// <param name="Folder">Gehört dem, der es vorbereitet hat, bis ein Auftrag damit beginnt.</param>
/// <param name="Reach">Von wo es seine Downloads holen darf.</param>
public sealed record PreparedPackage(string Folder, ModuleManifest Manifest, PackageOrigin Origin, string Content, NetworkReach Reach)
{
    public InstalledVersion Version => new(Manifest.Version.ToString(), Origin.Source, Content, Origin.Address);
}

/// <summary>Ein Paket, das mit dem Image kam.</summary>
public sealed record ImagePackage(string File, ModuleManifest Manifest, string Content);

/// <summary>Bereitet Pakete vor und kennt die im Image.</summary>
/// <param name="imageDirectory">null oder nicht vorhanden: Im Image liegt keines.</param>
public sealed class PackageStore(ModuleStorage storage, string? imageDirectory, ILogger<PackageStore> logger)
{
    private static readonly PackageLimits Limits = new();

    private volatile IReadOnlyList<ImagePackage> _image = [];

    /// <summary>Je Modul die höchste Version. Leer, bis <see cref="LoadImageAsync"/> fertig ist.</summary>
    public IReadOnlyList<ImagePackage> Image => _image;

    /// <summary>
    /// Je Modul das Paket im Image mit der höchsten Version. Entpackt nichts, damit es keinen Start aufhält. Was sich nicht
    /// lesen lässt, fehlt; ins Log schreibt es <see cref="LoadImageAsync"/>.
    /// </summary>
    public IReadOnlyList<(string File, ModuleManifest Manifest)> ReadManifests()
    {
        var found = new List<(string File, ModuleManifest Manifest)>();
        foreach (var file in ImageFiles())
            try
            {
                found.Add((file, ModulePackage.ReadManifest(file)));
            }
            catch (Exception ex) when (ex is PackageException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
            }
        return [.. found.GroupBy(package => package.Manifest.Id).Select(own => own.MaxBy(package => package.Manifest.Version)!)];
    }

    /// <exception cref="PackageException">Das Paket ist nicht in Ordnung.</exception>
    public async Task<PreparedPackage> PrepareAsync(string zipFile, PackageOrigin origin, NetworkReach reach, CancellationToken ct)
    {
        var folder = storage.NewStagingPath();
        var manifest = await ModulePackage.UnpackAsync(zipFile, folder, Limits, ct);
        try
        {
            return new PreparedPackage(folder, manifest, origin, await PackageContent.HashAsync(folder, ct), reach);
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    /// <summary>Was ein Admin erfährt, wenn <see cref="PrepareAsync"/> nicht schreiben konnte.</summary>
    public static RejectedException CannotWrite(Exception ex) => new(
        T($"The package could not be unpacked on the server. Is there enough space left? ({ex.Message})"),
        StatusCodes.Status507InsufficientStorage);

    public static void Discard(PreparedPackage package)
    {
        if (Directory.Exists(package.Folder))
            Directory.Delete(package.Folder, recursive: true);
    }

    /// <summary>
    /// Liest die Pakete im Image. Dafür entpackt der Kern sie, denn nur der Inhalt sagt, ob sich bei gleicher Version etwas
    /// geändert hat. Fehlerhafte stehen im Log und halten die übrigen nicht auf.
    /// </summary>
    public async Task LoadImageAsync(CancellationToken ct)
    {
        var found = new List<ImagePackage>();
        foreach (var file in ImageFiles())
            try
            {
                var package = await PrepareAsync(file, PackageOrigin.Image, NetworkReach.Anywhere, ct);
                Discard(package);
                found.Add(new ImagePackage(file, package.Manifest, package.Content));
            }
            catch (Exception ex) when (ex is PackageException or IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "The package {File} in the image is not in order", file);
            }
        _image = [.. found.GroupBy(package => package.Manifest.Id).Select(own => own.MaxBy(package => package.Manifest.Version)!)];
    }

    private string[] ImageFiles()
    {
        try
        {
            return Directory.Exists(imageDirectory)
                ? [.. Directory.GetFiles(imageDirectory, "*.zip").Order(StringComparer.Ordinal)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The folder {Folder} with the packages in the image is not readable", imageDirectory);
            return [];
        }
    }
}
