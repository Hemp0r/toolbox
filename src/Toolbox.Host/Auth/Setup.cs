using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Auth;

/// <summary>
/// Die Einrichtung macht genau einmal jemanden zum Admin. Danach hilft nur noch "toolbox user admin" im Container.
/// </summary>
public sealed class Setup(
    CoreDbContext db, Admins admins, GroupSettings settings, ModuleAdministration modules, TimeProvider time,
    ILogger<Setup> logger)
{
    /// <summary>Ob dieser Nutzer sie sieht und abschließen darf.</summary>
    public async Task<bool> IsForAsync(Guid userId, CancellationToken ct)
    {
        if (await db.Setup.AnyAsync(ct))
            return false;

        if (settings.AdminGroup is not null || await db.Users.AnyAsync(u => u.IsAdmin && !u.Disabled, ct))
            return await admins.IsAdminAsync(userId, ct);

        // Nicht, wer nach dem Update zuerst kommt, sondern wer die Toolbox am längsten benutzt.
        return await db.Users.Where(u => !u.Disabled)
            .OrderBy(u => u.CreatedAt).ThenBy(u => u.Id)
            .Select(u => u.Id)
            .FirstOrDefaultAsync(ct) == userId;
    }

    /// <summary>Speichert die Regeln und macht den Nutzer zum Admin, beides oder nichts.</summary>
    /// <returns>false, wenn die Einrichtung nicht für ihn ist, auch weil sie gerade jemand abgeschlossen hat.</returns>
    public async Task<bool> CompleteAsync(Guid userId, IReadOnlyDictionary<string, ModuleRules> rules, CancellationToken ct)
    {
        // Sperrt SQLite von Anfang an zum Schreiben: gleichzeitige Anfragen prüfen nacheinander.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await IsForAsync(userId, ct))
            return false;

        foreach (var (id, rule) in rules)
            await modules.ApplyAsync(id, rule, ct);
        // Wer es über die Gruppe ist, bleibt es auch nur über sie.
        if (settings.AdminGroup is null)
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(user => user.SetProperty(u => u.IsAdmin, true), ct);
        db.Setup.Add(new CompletedSetup { CompletedAt = time.GetUtcNow().UtcDateTime, CompletedBy = userId });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        logger.LogInformation("Einrichtung abgeschlossen von {UserId}", userId);
        foreach (var (id, rule) in rules)
            modules.Finish(id, rule);
        return true;
    }
}
