using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Pages;

/// <summary>
/// Damit bekommt der iframe eines Moduls dessen Dateien, denn ein Cookie schickt er nicht mit. Ein Ticket gilt für einen Nutzer,
/// seine Sitzung und genau ein installiertes Paket. Es ist verschlüsselt und nirgends gespeichert.
/// </summary>
public sealed class PageTickets(
    IDataProtectionProvider protection, ModuleCatalog catalog, IServiceScopeFactory scopes, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    private readonly IDataProtector _protector = protection.CreateProtector("Toolbox.Pages.PageTickets.v1");

    private sealed record Ticket(string Module, string Package, string User, string Stamp, string Login, long Expires);

    /// <param name="session">Die Sitzung, mit der das Ticket endet.</param>
    public string Create(ClaimsPrincipal session, InstalledModule module)
    {
        var ticket = new Ticket(
            module.Id, Path.GetFileName(module.PackageFolder), Claim(ToolboxClaims.UserId), Claim(ToolboxClaims.Stamp),
            Claim(ToolboxClaims.Login), time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds());
        return WebEncoders.Base64UrlEncode(_protector.Protect(JsonSerializer.SerializeToUtf8Bytes(ticket)));

        string Claim(string type) => session.FindFirstValue(type)
            ?? throw new InvalidOperationException($"Der Sitzung fehlt \"{type}\".");
    }

    /// <returns>null, wenn das Ticket nicht oder nicht mehr gilt.</returns>
    public async Task<InstalledModule?> FindAsync(string ticket, CancellationToken ct)
    {
        if (Read(ticket) is not { } known || time.GetUtcNow().ToUnixTimeSeconds() >= known.Expires
            || PageOf(catalog.Find(known.Module)) is not { } module || Path.GetFileName(module.PackageFolder) != known.Package)
            return null;

        // Dieselben Prüfungen wie bei einer Anfrage mit Cookie.
        var session = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ToolboxClaims.Kind, ToolboxClaims.Session), new Claim(ToolboxClaims.UserId, known.User),
            new Claim(ToolboxClaims.Stamp, known.Stamp), new Claim(ToolboxClaims.Login, known.Login),
        ]));
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserSessions>().IsValidAsync(session, ct)
            && (await scope.ServiceProvider.GetRequiredService<ModuleAccess>()
                .UsableAsync(Guid.Parse(known.User, CultureInfo.InvariantCulture), ct)).Contains(module.Id)
                ? module : null;
    }

    /// <returns>Das installierte Modul, wenn es eine Webseite hat und laufen kann.</returns>
    public static InstalledModule? PageOf(ModuleEntry? entry)
        => entry is { IsActive: true, Installed: { Manifest.Page: not null } module } ? module : null;

    private Ticket? Read(string ticket)
    {
        try
        {
            return JsonSerializer.Deserialize<Ticket>(_protector.Unprotect(WebEncoders.Base64UrlDecode(ticket)));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }
}
