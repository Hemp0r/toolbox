using System.Globalization;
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

    /// <summary>Jede Anmeldung bekommt eine eigene, auch die desselben Nutzers.</summary>
    public const string SessionId = "sid";

    /// <summary>Zeitpunkt des Logins in Unix-Sekunden.</summary>
    public const string Login = "login";

    /// <summary><see cref="Session"/>, <see cref="Token"/> oder <see cref="Agent"/>.</summary>
    public const string Kind = "kind";

    /// <summary>Ein Modul, das ein Token benutzen darf.</summary>
    public const string Module = "module";

    /// <summary>Gesetzt, wenn ein KI-Agent auch schreiben darf.</summary>
    public const string Write = "write";

    public const string Session = "session";
    public const string Token = "token";
    public const string Agent = "agent";
}

/// <summary>Macht aus einer Anmeldung bei Authelia eine eigene Sitzung und prüft sie bei jeder Anfrage.</summary>
public sealed class UserSessions(CoreDbContext db, TimeProvider time)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    /// <summary>Legt den Nutzer beim ersten Mal an und übernimmt einen geänderten Namen.</summary>
    /// <param name="groups">null, wenn die Gruppen nicht gelesen wurden; dann bleiben die gespeicherten stehen.</param>
    /// <returns>null, wenn der Nutzer gesperrt ist.</returns>
    public async Task<ClaimsPrincipal?> CreateAsync(
        string issuer, string subject, string name, string[]? groups, CancellationToken ct)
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
        if (groups is not null)
        {
            user.Groups = groups;
            user.GroupsReadAt = time.GetUtcNow().UtcDateTime;
        }

        await db.SaveChangesAsync(ct);

        var identity = new ClaimsIdentity(
            [
                new Claim(ToolboxClaims.UserId, user.Id.ToString()),
                new Claim(ToolboxClaims.Name, user.Name),
                new Claim(ToolboxClaims.Stamp, user.SessionStamp.ToString()),
                new Claim(ToolboxClaims.Kind, ToolboxClaims.Session),
                new Claim(ToolboxClaims.SessionId, Guid.NewGuid().ToString("N")),
                new Claim(ToolboxClaims.Login, time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme, ToolboxClaims.Name, roleType: null);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>Beendet alle Sitzungen des Nutzers, auch die kopierter Cookies. Tokens bleiben gültig.</summary>
    public Task EndAllAsync(Guid userId, CancellationToken ct)
    {
        var stamp = Guid.NewGuid();
        return db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(user => user.SetProperty(u => u.SessionStamp, stamp), ct);
    }

    /// <summary>
    /// Gilt höchstens 7 Tage ab dem Login und nicht mehr, sobald der Nutzer gesperrt oder sein
    /// Sitzungsstempel erneuert ist.
    /// </summary>
    public async Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!principal.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            || !Guid.TryParse(principal.FindFirstValue(ToolboxClaims.UserId), out var id)
            || !Guid.TryParse(principal.FindFirstValue(ToolboxClaims.Stamp), out var stamp)
            || !long.TryParse(principal.FindFirstValue(ToolboxClaims.Login), NumberStyles.None,
                CultureInfo.InvariantCulture, out var login)
            || time.GetUtcNow().ToUnixTimeSeconds() - login >= MaxAge.TotalSeconds)
            return false;

        return await db.Users.AnyAsync(u => u.Id == id && !u.Disabled && u.SessionStamp == stamp, ct);
    }
}
