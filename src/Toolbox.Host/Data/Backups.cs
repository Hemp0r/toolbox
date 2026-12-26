using System.Globalization;
using Microsoft.Data.Sqlite;
using Toolbox.Abstractions;

namespace Toolbox.Host.Data;

/// <summary>Sicherungen der Datenbank unter &lt;data&gt;/backups, benannt &lt;prefix&gt;-yyyyMMdd-HHmmss.db.</summary>
public sealed class Backups(DataDirectory data, ToolboxDatabase database, TimeProvider time)
{
    public async Task<string> CreateAsync(string prefix, CancellationToken ct)
    {
        Directory.CreateDirectory(data.BackupDirectory);
        var target = Path.Combine(data.BackupDirectory, BackupFiles.Name(prefix, time));
        var temporary = target + ".tmp";

        // Reste eines Abbruchs, etwa durch Stromausfall.
        foreach (var leftover in Directory.GetFiles(data.BackupDirectory, "*.db.tmp"))
            File.Delete(leftover);

        // Erst vollständig schreiben, dann umbenennen: eine *.db ist nie halb fertig.
        try
        {
            await using (var connection = new SqliteConnection(database.ConnectionString))
            {
                await connection.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "VACUUM INTO $target";
                command.Parameters.AddWithValue("$target", temporary);
                await command.ExecuteNonQueryAsync(ct);
            }
            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Der ursprüngliche Fehler zählt; den Rest holt die nächste Sicherung.
            }
            throw;
        }

        foreach (var old in BackupFiles.NewestFirst(data.BackupDirectory, prefix).Skip(BackupFiles.KeptPerPrefix))
            File.Delete(old);

        return target;
    }

    /// <returns>Zeitpunkt der neuesten Sicherung mit diesem Präfix, sonst null.</returns>
    public DateTime? Newest(string prefix)
        => BackupFiles.NewestFirst(data.BackupDirectory, prefix).FirstOrDefault() is { } newest
            ? BackupFiles.TimeOf(newest, prefix) : null;
}

/// <summary>Namen der Sicherungen, gleich für den Kern und für Module.</summary>
internal static class BackupFiles
{
    public const int KeptPerPrefix = 7;

    private const string TimeFormat = "yyyyMMdd-HHmmss";

    public static string Name(string prefix, TimeProvider time)
        => $"{prefix}-{time.GetUtcNow().UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)}.db";

    public static DateTime TimeOf(string file, string prefix)
        => DateTime.ParseExact(
            Path.GetFileNameWithoutExtension(file)[(prefix.Length + 1)..], TimeFormat,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static IEnumerable<string> NewestFirst(string directory, string prefix)
        => Directory.Exists(directory)
            ? Directory.GetFiles(directory, $"{prefix}-????????-??????.db").OrderDescending(StringComparer.Ordinal)
            : [];
}
