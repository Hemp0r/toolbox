using System.IO.Compression;

namespace Toolbox.Host.Packages;

/// <summary>
/// Schreibt den Inhalt eines Archivs in einen Ordner, gleich ob ZIP oder Tar. Prüft dabei Pfade, Doppeltes, Anzahl und Größe,
/// denn keine Angabe darin ist verlässlich.
/// </summary>
/// <param name="executable">Ob die Datei mit diesem Namen ausführbar wird. Was das Archiv dazu sagt, zählt nicht.</param>
internal sealed class PackageWriter(string folder, PackageLimits limits, Func<string, bool> executable)
{
    public const UnixFileMode Readable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    public const UnixFileMode Executable =
        Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    // Ohne Groß und Klein, sonst entschiede das Dateisystem, welche der beiden Dateien gewinnt.
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private int _entries;

    public long Bytes { get; private set; }

    public int Files => _files.Count;

    /// <summary>Diesen Namen schreibt der Kern selbst.</summary>
    public void Reserve(string name) => _files.Add(name);

    /// <summary>Alle Einträge einer ZIP.</summary>
    public async Task AddZipAsync(string file, CancellationToken ct)
    {
        try
        {
            await using (var stream = File.OpenRead(file))
                ZipDirectory.Check(stream, limits.Files);
            await using var zip = await ZipFile.OpenReadAsync(file, ct);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                // Die Art der Datei unter Unix; 0 schreiben Programme unter Windows.
                if (((entry.ExternalAttributes >> 16) & 0xF000) is not (0 or 0x8000 or 0x4000))
                    throw NoRegularFile(name);
                if (name.EndsWith('/'))
                {
                    AddFolder(name[..^1]);
                    continue;
                }
                CheckFile(name);
                await using var content = await entry.OpenAsync(ct);
                await WriteAsync(name, content, ct);
            }
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException(T($"The package is not a readable ZIP file."), ex);
        }
    }

    public void AddFolder(string name)
    {
        CheckPath(name);
        // Eine Datei darüber wäre genauso ein Irrtum.
        AddParents(name + "/", name);
        CreateFolder(Path.Combine(folder, name));
    }

    public async Task AddFileAsync(string name, Stream content, CancellationToken ct)
    {
        CheckFile(name);
        await WriteAsync(name, content, ct);
    }

    public static PackageException NoRegularFile(string name)
        => new(T($"\"{ModulePackage.Printable(name)}\" is not a regular file but, for example, a link."));

    public static void CreateFolder(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, Executable);
    }

    private void CheckFile(string name)
    {
        CheckPath(name);
        if (!_files.Add(name) || _folders.Contains(name))
            throw Twice(name);
        AddParents(name, name);
    }

    private void CheckPath(string name)
    {
        if (++_entries > limits.Files)
            throw new PackageException(T($"There are more than {limits.Files} files."));
        if (!PackagePath.IsValid(name))
            throw new PackageException(T($"The path \"{ModulePackage.Printable(name)}\" is not allowed."));
    }

    private void AddParents(string path, string name)
    {
        for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
        {
            _folders.Add(path[..slash]);
            if (_files.Contains(path[..slash]))
                throw Twice(name);
        }
    }

    private static PackageException Twice(string name) => new(T($"\"{ModulePackage.Printable(name)}\" appears twice."));

    /// <summary>Zählt, was wirklich ankommt. Die Größe im Archiv kann falsch sein.</summary>
    private async Task WriteAsync(string name, Stream content, CancellationToken ct)
    {
        var path = Path.Combine(folder, name);
        CreateFolder(Path.GetDirectoryName(path)!);
        await using (var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write }))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                Bytes += read;
                if (Bytes > limits.UnpackedBytes)
                    throw new PackageException(T($"It is too large when unpacked."));
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            // Sonst stünde nach einem Stromausfall vielleicht eine leere Datei im Paket.
            file.Flush(flushToDisk: true);
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, executable(name) ? Executable : Readable);
    }
}
