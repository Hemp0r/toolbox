using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Auth;

/// <summary>Admin ist, wer dazu ernannt wurde oder in der Admin-Gruppe steht. Zugriff auf Module gibt das nicht.</summary>
public sealed class Admins(CoreDbContext db, GroupSettings settings)
{
    /// <returns>Für gesperrte und unbekannte Nutzer immer false.</returns>
    public async Task<bool> IsAdminAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && !u.Disabled, ct);
        return user is not null && (user.IsAdmin
            || (settings is { Enabled: true, AdminGroup: { } group } && user.Groups.Contains(group)));
    }
}

/// <summary>Verlangt einen Admin im Browser. Tokens und Agenten verwalten nie, auch nicht die eines Admins.</summary>
internal sealed record AdminRequirement : IAuthorizationRequirement;

internal sealed class AdminHandler(Admins admins, IHttpContextAccessor http) : AuthorizationHandler<AdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        if (context.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            && Guid.TryParse(context.User.FindFirstValue(ToolboxClaims.UserId), out var id)
            && await admins.IsAdminAsync(id, http.HttpContext?.RequestAborted ?? CancellationToken.None))
            context.Succeed(requirement);
    }
}
