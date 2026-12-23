namespace Toolbox.Host.Data;

/// <summary>
/// Sichert vor einer Migration, aber je Satz ausstehender Migrationen nur einmal. Sonst verdrängt
/// eine dauerhaft fehlschlagende Migration mit jedem Neustart die Sicherung von vor dem Update.
/// </summary>
public sealed class PreMigrationBackup(DataDirectory data, Backups backups, ILogger<PreMigrationBackup> logger)
{
    private string RecordFile => Path.Combine(data.Root, "pre-migration.pending");

    public async Task CreateOnceAsync(IEnumerable<string> pending, CancellationToken ct)
    {
        var record = string.Join('\n', pending.Order(StringComparer.Ordinal));
        if (File.Exists(RecordFile) && await File.ReadAllTextAsync(RecordFile, ct) == record)
            return;

        var backup = await backups.CreateAsync("pre-migration", ct);
        logger.LogInformation("Sicherung vor der Migration: {Backup}", backup);
        // Erst nach gelungener Sicherung merken.
        await File.WriteAllTextAsync(RecordFile, record, ct);
    }

    /// <summary>Nichts steht mehr aus: die nächste Migration wird wieder gesichert.</summary>
    public void Forget() => File.Delete(RecordFile);
}
