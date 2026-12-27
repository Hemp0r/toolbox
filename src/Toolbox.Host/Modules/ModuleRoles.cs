using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Modules;

/// <summary>Welche Rollen ein Nutzer in einem Modul hat. Durchsetzen muss sie das Modul.</summary>
public sealed class ModuleRoles(IServiceScopeFactory scopes, GroupSettings settings)
{
    /// <returns>Für <c>Toolbox-Roles</c>: IDs mit Komma getrennt.</returns>
    public async Task<string> HeaderAsync(ClaimsPrincipal user, InstalledModule module, CancellationToken ct)
        => string.Join(',', await OfAsync(user, module, ct));

    /// <returns>Nur Rollen, die dieses Manifest kennt.</returns>
    public async Task<IReadOnlyList<string>> OfAsync(ClaimsPrincipal user, InstalledModule module, CancellationToken ct)
    {
        if (module.Manifest is not { Roles: { Count: > 0 } roles }
            || !Guid.TryParse(user.FindFirstValue(ToolboxClaims.UserId), out var userId))
            return [];

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var id = userId.ToString("D");
        var groups = settings.Enabled
            ? (await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct))?.Groups ?? [] : [];
        var granted = await db.Roles
            .Where(g => g.ModuleId == module.Id
                && (g.Kind == GrantKind.User && g.Subject == id || g.Kind == GrantKind.Group && groups.Contains(g.Subject)))
            .Select(g => g.Role)
            .ToListAsync(ct);
        return [.. roles.Select(role => role.Id).Where(granted.Contains)];
    }
}
