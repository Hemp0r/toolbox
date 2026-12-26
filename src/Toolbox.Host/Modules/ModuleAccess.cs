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

        var rules = await db.Modules.AsNoTracking().ToDictionaryAsync(m => m.ModuleId, ct);
        // Ohne Eintrag gehört ein Modul im Kern allen, ein installiertes niemandem: Dessen Regeln fehlen nur, wenn eine
        // ältere toolbox.db zurückgespielt wurde.
        var usable = catalog.Entries
            .Where(e => rules.TryGetValue(e.Id, out var rule) ? rule is { Disabled: false, Restricted: false } : e.Installed is null)
            .Select(e => e.Id).ToHashSet();
        var restricted = rules.Values.Where(m => m is { Disabled: false, Restricted: true }).Select(m => m.ModuleId).ToList();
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
