using System.Runtime.InteropServices;

namespace Toolbox.Host.Data;

/// <summary>Der Ordner für alles, was einen Neustart überstehen muss.</summary>
public sealed class DataDirectory(string path)
{
    public string Root { get; } = Path.GetFullPath(path);

    public string DatabaseFile => Path.Combine(Root, "toolbox.db");

    public string BackupDirectory => Path.Combine(Root, "backups");

    /// <summary>Legt den Ordner an und bricht mit verständlicher Meldung ab, wenn Rechte fehlen.</summary>
    public void EnsureWritable()
    {
        var checking = Root;
        try
        {
            Directory.CreateDirectory(Root);
            Probe(Root);

            checking = BackupDirectory;
            if (Directory.Exists(BackupDirectory))
                Probe(BackupDirectory);

            checking = DatabaseFile;
            if (File.Exists(DatabaseFile))
                File.Open(DatabaseFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite).Dispose();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var user = OperatingSystem.IsWindows() ? Environment.UserName : $"Benutzer-ID {geteuid()}";
            throw new InvalidOperationException(
                $"\"{checking}\" ist für {user} nicht beschreibbar. "
                + "Bitte Besitzer und Rechte des Datenordners prüfen.",
                ex);
        }
    }

    private static void Probe(string directory)
    {
        var file = Path.Combine(directory, $".write-test-{Guid.NewGuid():n}");
        File.WriteAllBytes(file, []);
        File.Delete(file);
    }

    [DllImport("libc")]
    private static extern uint geteuid();
}
