using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Auth;

public static class ToolboxClaims
{
    public const string UserId = "uid";
    public const string Name = "name";
    public const string Stamp = "stamp";

    /// <summary><see cref="Session"/> oder <see cref="Token"/>.</summary>
    public const string Kind = "kind";

    /// <summary>Ein Modul, das ein Token benutzen darf.</summary>
    public const string Module = "module";

    public const string Session = "session";
    public const string Token = "token";
}

/// <summary>Macht aus einer Anmeldung bei Authelia eine eigene Sitzung und prüft sie bei jeder Anfrage.</summary>
public sealed class UserSessions(CoreDbContext db, TimeProvider time)
{
    /// <summary>Legt den Nutzer beim ersten Mal an und übernimmt einen geänderten Namen.</summary>
    /// <returns>null, wenn der Nutzer gesperrt ist.</returns>
    public async Task<ClaimsPrincipal?> CreateAsync(string issuer, string subject, string name, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Issuer == issuer && u.Subject == subject, ct);
        if (user is null)
        {
            user = new User
            {
                Issuer = issuer,
                Subject = subject,
                Name = name,
                SessionStamp = Guid.NewGuid(),
                CreatedAt = time.GetUtcNow().UtcDateTime,
            };
            db.Users.Add(user);
        }

        if (user.Disabled)
            return null;

        user.Name = name;
        await db.SaveChangesAsync(ct);

        var identity = new ClaimsIdentity(
            [
                new Claim(ToolboxClaims.UserId, user.Id.ToString()),
                new Claim(ToolboxClaims.Name, user.Name),
                new Claim(ToolboxClaims.Stamp, user.SessionStamp.ToString()),
                new Claim(ToolboxClaims.Kind, ToolboxClaims.Session),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme, ToolboxClaims.Name, roleType: null);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>Gilt nicht mehr, sobald der Nutzer gesperrt oder sein Sitzungsstempel erneuert ist.</summary>
    public async Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!principal.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            || !Guid.TryParse(principal.FindFirstValue(ToolboxClaims.UserId), out var id)
            || !Guid.TryParse(principal.FindFirstValue(ToolboxClaims.Stamp), out var stamp))
            return false;

        return await db.Users.AnyAsync(u => u.Id == id && !u.Disabled && u.SessionStamp == stamp, ct);
    }
}
