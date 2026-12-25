using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Host.Modules;

/// <summary>
/// Welche Module ein Nutzer benutzen darf. Gilt für Sitzung, Token und Agenten gleich und wird bei jeder Anfrage
/// neu gelesen, damit entzogener Zugriff sofort wirkt.
/// </summary>
public sealed class ModuleAccess(CoreDbContext db, ModuleCatalog catalog, GroupSettings settings)
{
    /// <returns>
    /// Alle IDs aus dem Katalog, die nicht abgeschaltet und für diesen Nutzer frei sind, auch die fehlerhafter Module.
    /// </returns>
    public async Task<IReadOnlySet<string>> UsableAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && !u.Disabled, ct);
        if (user is null)
            return new HashSet<string>();

        var changed = await db.Modules.AsNoTracking().Where(m => m.Disabled || m.Restricted).ToListAsync(ct);
        var usable = catalog.Entries.Select(e => e.Id).Except(changed.Select(m => m.ModuleId)).ToHashSet();
        var restricted = changed.Where(m => !m.Disabled).Select(m => m.ModuleId).ToList();
        if (restricted is [])
            return usable;

        var id = userId.ToString("D");
        var groups = settings.Enabled ? user.Groups : [];
        var granted = await db.Grants
            .Where(g => (g.Kind == GrantKind.User && g.Subject == id)
                || (g.Kind == GrantKind.Group && groups.Contains(g.Subject)))
            .Select(g => g.ModuleId)
            .ToListAsync(ct);
        usable.UnionWith(catalog.Entries.Select(e => e.Id).Intersect(restricted).Intersect(granted));
        return usable;
    }
}
