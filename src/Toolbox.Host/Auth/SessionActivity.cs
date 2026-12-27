using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

namespace Toolbox.Host.Auth;

/// <summary>
/// Beendet eine Sitzung nach 8 Stunden ohne Nutzung. Die letzte Nutzung steht in einem eigenen Cookie, dessen Name die Sitzung
/// nennt. Erneuerte jede Antwort das Cookie der Anmeldung, brächte eine Antwort von vor einem Wechsel den vorigen Nutzer zurück:
/// Der Browser nimmt, was zuletzt ankommt, und der Server erfährt es nicht. So trifft sie nur das Cookie ihrer eigenen Sitzung.
/// </summary>
internal sealed class SessionActivity(IDataProtectionProvider protection, TimeProvider time)
{
    private const string CookiePrefix = "__Host-toolbox-activity.";

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(8);

    // Beim An- und Abmelden wird nur aufgeräumt und nichts erneuert.
    private static readonly object Ended = new();

    /// <summary>
    /// Fehlt das Cookie oder ist es fremd, zählt die Anmeldung als letzte Nutzung. Es wegzulassen verlängert also nie etwas.
    /// </summary>
    /// <param name="session">Eine Sitzung, die <see cref="UserSessions.IsValidAsync"/> schon geprüft hat.</param>
    public bool IsIdle(HttpContext context, ClaimsPrincipal session)
    {
        if (session.FindFirstValue(ToolboxClaims.SessionId) is not { } id)
            return true;

        var login = DateTimeOffset.FromUnixTimeSeconds(
            long.Parse(session.FindFirstValue(ToolboxClaims.Login)!, CultureInfo.InvariantCulture));
        var last = Read(context.Request, id) is { } used && used > login ? used : login;
        return time.GetUtcNow() - last > IdleTimeout;
    }

    /// <summary>Gibt der Antwort mit, dass die Sitzung jetzt benutzt wurde.</summary>
    public void Renew(HttpContext context, ClaimsPrincipal session, CookieBuilder cookie)
    {
        var id = session.FindFirstValue(ToolboxClaims.SessionId)!;
        var value = Protector(id).Protect(time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        // Erst mit den Kopfzeilen, denn eine Fehlerseite leert sie vorher.
        context.Response.OnStarting(() =>
        {
            if (context.Items.ContainsKey(Ended))
                return Task.CompletedTask;

            context.Response.Cookies.Append(CookiePrefix + id, value, cookie.Build(context));
            // Mit Cookie darf nichts in einen Cache.
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
    }

    /// <summary>Nimmt beim An- und Abmelden mit, was von früheren Sitzungen dieses Browsers übrig ist.</summary>
    public static void Clear(HttpContext context, CookieBuilder cookie)
    {
        context.Items[Ended] = true;
        foreach (var name in context.Request.Cookies.Keys.Where(k => k.StartsWith(CookiePrefix, StringComparison.Ordinal)))
            context.Response.Cookies.Delete(name, cookie.Build(context));
    }

    private DateTimeOffset? Read(HttpRequest request, string id)
    {
        if (request.Cookies[CookiePrefix + id] is not { } value)
            return null;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(long.Parse(Protector(id).Unprotect(value), CultureInfo.InvariantCulture));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    // Mit der Sitzung im Zweck gilt der Inhalt unter keinem anderen Namen.
    private IDataProtector Protector(string id) => protection.CreateProtector("Toolbox.Auth.SessionActivity.v1", id);
}
