using Toolbox.Abstractions;
using Toolbox.Host.Data;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>
/// Sichert module.db nach &lt;backups&gt;/&lt;id&gt;. Kopiert wird nur, solange das Modul steht, denn als Datenbank öffnet der Kern
/// die Datei nie: Sie gehört dem Modul, und ein Fehler in SQLite träfe den Kern. Aus demselben Grund folgt er keiner
/// Verknüpfung.
/// </summary>
/// <param name="directory">Für die Sicherungen aller Module.</param>
public sealed class ModuleBackups(string directory, TimeProvider time)
{
    public const string Daily = "daily";
    public const string PreMigration = "pre-migration";

    // Nach einem Absturz steht das Neueste nur hier. "-shm" baut SQLite selbst wieder auf.
    private static readonly string[] Companions = ["-wal", "-journal"];

    /// <summary>Nur innerhalb eines Holds oder beim Start vor "migrate".</summary>
    /// <returns>Dateiname; null, wenn es noch keine Daten gibt.</returns>
    /// <exception cref="ModuleStartException">Es ist keine gewöhnliche Datei.</exception>
    public async Task<string?> CreateAsync(InstalledModule module, string prefix, CancellationToken ct)
    {
        if (Find(module, "") is not { } database)
            return null;
        FileInfo[] files = [.. Companions.Select(companion => Find(module, companion)).OfType<FileInfo>(), database];
        var folder = Path.Combine(directory, module.Id);
        // Sonst verdrängte eine Migration, die dauernd scheitert, alle anderen Sicherungen.
        if (prefix == PreMigration && BackupFiles.NewestFirst(folder, prefix).FirstOrDefault() is { } newest && IsSame(files, newest))
            return Path.GetFileName(newest);

        Directory.CreateDirectory(folder);
        foreach (var leftover in Directory.GetFiles(folder, "*.tmp"))
            File.Delete(leftover);
        var target = Path.Combine(folder, BackupFiles.Name(prefix, time));
        // Alles daneben schreiben, dann umbenennen, die Datenbank zuletzt: Erst mit ihr gibt es die Sicherung.
        var copies = files.Select(file => (Source: file.FullName, Target: target + SuffixOf(file))).ToList();
        try
        {
            foreach (var (source, copy) in copies)
                await CopyAsync(source, copy + ".tmp", ct);
            foreach (var (_, copy) in copies)
                File.Move(copy + ".tmp", copy, overwrite: true);
        }
        catch
        {
            foreach (var (_, copy) in copies)
                File.Delete(copy + ".tmp");
            throw;
        }

        foreach (var old in BackupFiles.NewestFirst(folder, prefix).Skip(BackupFiles.KeptPerPrefix))
            // Ging die Uhr zurück, sähe gerade die neue am ältesten aus.
            foreach (var suffix in (string[])["", .. Companions])
                if (old != target)
                    File.Delete(old + suffix);
        return Path.GetFileName(target);
    }

    /// <summary>Ersetzt module.db durch eine Sicherung. Wird es dabei unterbrochen, geht es noch einmal von vorn.</summary>
    /// <param name="name">Was <see cref="CreateAsync"/> genannt hat.</param>
    /// <param name="discardFirst">
    /// Löscht die jetzigen Daten vor dem Kopieren. Hat eine Migration die Platte gefüllt, fehlte sonst der Platz. Nur, wenn der
    /// Aufrufer vermerkt hat, dass sie nicht zu gebrauchen sind: Bricht es ab, sind sie weg.
    /// </param>
    public async Task RestoreAsync(InstalledModule module, string name, CancellationToken ct, bool discardFirst = false)
    {
        CheckFolder(module);
        Directory.CreateDirectory(module.DataFolder);
        var backup = Path.Combine(directory, module.Id, Path.GetFileName(name));
        if (!File.Exists(backup))
            throw new ModuleStartException($"Die Sicherung {name} fehlt.");

        // Neben dem Datenordner: Darin könnte das Modul an diesem Namen eine Verknüpfung hinterlassen haben.
        var database = Path.Combine(module.DataFolder, ModuleProtocol.DatabaseFile);
        var suffixes = ((string[])["", .. Companions]).Where(suffix => File.Exists(backup + suffix)).ToList();
        var sources = new List<FileStream>();
        try
        {
            // Erst öffnen: Ist die Sicherung nicht lesbar, bleibt alles, wie es ist.
            foreach (var suffix in suffixes)
                sources.Add(File.OpenRead(backup + suffix));
            if (discardFirst)
                DeleteData(["", "-shm", .. Companions]);
            foreach (var (source, suffix) in sources.Zip(suffixes))
                await CopyAsync(source, TemporaryOf(suffix), ct);
        }
        catch
        {
            // Sonst fehlte der Platz auch allen anderen.
            foreach (var suffix in suffixes)
                File.Delete(TemporaryOf(suffix));
            throw;
        }
        finally
        {
            foreach (var source in sources)
                await source.DisposeAsync();
        }
        DeleteData(["-shm", .. Companions]);
        foreach (var suffix in suffixes)
        {
            Delete(database + suffix);
            File.Move(TemporaryOf(suffix), database + suffix);
        }

        void DeleteData(string[] parts)
        {
            foreach (var suffix in parts)
                Delete(database + suffix);
        }

        string TemporaryOf(string suffix) => Path.Combine(module.Folder, $"restore{suffix}.tmp");
    }

    /// <summary>Ob die tägliche ansteht: Die letzte ist 24 Stunden alt, und seither hat sich etwas geändert.</summary>
    public bool IsDue(InstalledModule module)
    {
        if (Find(module, "") is not { } database)
            return false;
        var folder = Path.Combine(directory, module.Id);
        if (BackupFiles.NewestFirst(folder, Daily).FirstOrDefault() is not { } newest)
            return true;
        FileInfo[] files = [.. Companions.Select(companion => Find(module, companion)).OfType<FileInfo>(), database];
        return time.GetUtcNow().UtcDateTime - BackupFiles.TimeOf(newest, Daily) >= TimeSpan.FromHours(24) && !IsSame(files, newest);
    }

    public void DeleteAll(string moduleId)
    {
        var folder = Path.Combine(directory, moduleId);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    /// <summary>Wie viel Platz die Sicherungen brauchen.</summary>
    public long SizeOf(string moduleId)
    {
        var folder = new DirectoryInfo(Path.Combine(directory, moduleId));
        return folder.Exists ? folder.EnumerateFiles().Sum(file => file.Length) : 0;
    }

    /// <returns>null, wenn es die Datei nicht gibt oder sie leer ist. Das gilt auch für eine Pipe, an der man hängen bliebe.</returns>
    private static FileInfo? Find(InstalledModule module, string companion)
    {
        CheckFolder(module);
        var file = new FileInfo(Path.Combine(module.DataFolder, ModuleProtocol.DatabaseFile + companion));
        if (file.LinkTarget is not null)
            throw new ModuleStartException($"{file.Name} ist eine Verknüpfung, erwartet wird eine Datei.");
        return file is { Exists: true, Length: > 0 } ? file : null;
    }

    private static void CheckFolder(InstalledModule module)
    {
        if (new DirectoryInfo(module.DataFolder).LinkTarget is not null)
            throw new ModuleStartException("Der Datenordner ist eine Verknüpfung.");
    }

    // CopyAsync übernimmt den Zeitpunkt der letzten Änderung, daran ist derselbe Stand zu erkennen.
    private static bool IsSame(FileInfo[] files, string backup)
        => files.All(file => new FileInfo(backup + SuffixOf(file)) is { Exists: true } copy
                && copy.Length == file.Length && copy.LastWriteTimeUtc == file.LastWriteTimeUtc)
            && Companions.All(suffix => files.Any(file => SuffixOf(file) == suffix) || !File.Exists(backup + suffix));

    private static string SuffixOf(FileInfo file) => file.Name[ModuleProtocol.DatabaseFile.Length..];

    private static async Task CopyAsync(string source, string target, CancellationToken ct)
    {
        await using var from = File.OpenRead(source);
        await CopyAsync(from, target, ct);
    }

    private static async Task CopyAsync(FileStream from, string target, CancellationToken ct)
    {
        await using (var to = File.Create(target))
        {
            await from.CopyToAsync(to, ct);
            to.Flush(flushToDisk: true);
        }
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(from.Name));
    }

    /// <summary>Entfernt, was dort ist. Von einer Verknüpfung nur sie selbst.</summary>
    private static void Delete(string path)
    {
        if (Directory.Exists(path) && new FileInfo(path).LinkTarget is null)
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
    }
}
