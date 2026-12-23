using Toolbox.Abstractions;
using Toolbox.Host.Data;

namespace Toolbox.Host.Maintenance;

/// <summary>Legt eine neue "daily"-Sicherung an, sobald die letzte 24 Stunden alt ist.</summary>
public sealed class DailyBackupTask(Backups backups, TimeProvider time) : ICleanupTask
{
    private const string Prefix = "daily";

    public async Task RunAsync(CancellationToken ct)
    {
        if (backups.Newest(Prefix) is { } newest && time.GetUtcNow().UtcDateTime - newest < TimeSpan.FromHours(24))
            return;

        await backups.CreateAsync(Prefix, ct);
    }
}
