using Microsoft.Data.Sqlite;
using Toolbox.Abstractions;

namespace Toolbox.Host.Data;

/// <summary>
/// Sorgt dafür, dass nur ein Prozess migriert. Die Sperre ist die offene Datei, nicht ihr Vorhandensein:
/// endet der Prozess, auch hart, gibt das Betriebssystem sie frei.
/// </summary>
public static class MigrationLock
{
    /// <summary>Sperrt bis zum Dispose und räumt die Reste eines abgebrochenen Laufs weg.</summary>
    public static async Task<IDisposable> AcquireAsync(DataDirectory data, ToolboxDatabase database, CancellationToken ct)
    {
        var file = Open(Path.Combine(data.Root, "migration.lock"));
        try
        {
            if (File.Exists(data.DatabaseFile))
                await RemoveStaleEfLockAsync(database, ct);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static FileStream Open(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Migrationssperre \"{path}\" nicht zu bekommen: ein anderer Prozess migriert gerade "
                + "denselben Datenordner, oder die Rechte an der Datei fehlen.",
                ex);
        }
    }

    // EF Core sperrt SQLite über eine Zeile, die nach einem harten Abbruch liegen bleibt und
    // jeden weiteren Start endlos warten lässt. Mit der Dateisperre ist sie sicher verwaist.
    private static async Task RemoveStaleEfLockAsync(ToolboxDatabase database, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE name = '__EFMigrationsLock'";
        if (await command.ExecuteScalarAsync(ct) is 0L)
            return;

        command.CommandText = "DELETE FROM __EFMigrationsLock";
        await command.ExecuteNonQueryAsync(ct);
    }
}
