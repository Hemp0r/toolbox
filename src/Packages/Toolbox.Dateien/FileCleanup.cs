using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

/// <summary>
/// Löscht Abgelaufenes und danach alles, dem die andere Hälfte fehlt. Das passiert vor allem, wenn jemand eine Sicherung
/// zurückspielt: Darin stehen nur die Einträge.
/// </summary>
internal sealed class FileCleanup(DateienDbContext db, FileStore store, TimeProvider time) : ICleanupTask
{
    public async Task RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await db.Files.Where(f => f.ExpiresAt <= now).ExecuteDeleteAsync(ct);

        // Eine Stunde Abstand, denn bei einem neuen Upload gibt es die Datei kurz vor dem Eintrag.
        var stored = store.List(before: now.AddHours(-1));
        var known = await db.Files.Select(f => f.Id).ToHashSetAsync(ct);
        foreach (var id in stored.Where(id => !known.Contains(id)))
            store.Delete(id);

        // Kein Abstand nötig: Einen Eintrag gibt es erst nach seiner Datei, und gelöscht wird er vor ihr.
        foreach (var id in known.Where(id => !store.Exists(id)))
            await db.Files.Where(f => f.Id == id).ExecuteDeleteAsync(ct);
    }
}
