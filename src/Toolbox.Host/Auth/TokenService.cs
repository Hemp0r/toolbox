using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Auth;

public sealed record CreateTokenRequest(string Name, string[] Modules, int? ExpiresInDays);

public sealed record CreatedToken(Guid Id, string Token, DateTime ExpiresAt);

public sealed record TokenInfo(Guid Id, string Name, string[] Modules, DateTime CreatedAt, DateTime ExpiresAt);

/// <summary>Erzeugt, listet, widerruft und prüft API-Tokens. Gespeichert wird nur der Hash.</summary>
public sealed class TokenService(CoreDbContext db, TimeProvider time)
{
    private const string Prefix = "tbx_";

    /// <summary>Der Rückgabewert enthält das Token zum einzigen Mal im Klartext.</summary>
    public async Task<CreatedToken> CreateAsync(
        Guid userId, string name, string[] modules, TimeSpan lifetime, CancellationToken ct)
    {
        var secret = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow().UtcDateTime;
        var token = new ApiToken
        {
            UserId = userId,
            Name = name,
            Hash = Hash(secret),
            Modules = modules,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
        };
        db.Tokens.Add(token);
        await db.SaveChangesAsync(ct);
        return new CreatedToken(token.Id, secret, token.ExpiresAt);
    }

    public Task<List<TokenInfo>> ListAsync(Guid userId, CancellationToken ct)
        => db.Tokens
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new TokenInfo(t.Id, t.Name, t.Modules, t.CreatedAt, t.ExpiresAt))
            .ToListAsync(ct);

    /// <returns>false, wenn dieser Nutzer kein solches Token hat.</returns>
    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
        => await db.Tokens.Where(t => t.Id == id && t.UserId == userId).ExecuteDeleteAsync(ct) > 0;

    /// <returns>null, wenn das Token unbekannt oder abgelaufen oder sein Nutzer gesperrt ist.</returns>
    public async Task<ClaimsPrincipal?> AuthenticateAsync(string secret, CancellationToken ct)
    {
        var hash = Hash(secret);
        var found = await (
            from token in db.Tokens
            join user in db.Users on token.UserId equals user.Id
            where token.Hash == hash && !user.Disabled
            select new { token.Modules, token.ExpiresAt, user.Id, user.Name }).SingleOrDefaultAsync(ct);
        if (found is null || found.ExpiresAt <= time.GetUtcNow().UtcDateTime)
            return null;

        var identity = new ClaimsIdentity(
            [
                new Claim(ToolboxClaims.UserId, found.Id.ToString()),
                new Claim(ToolboxClaims.Name, found.Name),
                new Claim(ToolboxClaims.Kind, ToolboxClaims.Token),
                .. found.Modules.Select(module => new Claim(ToolboxClaims.Module, module)),
            ],
            TokenAuthenticationHandler.SchemeName, ToolboxClaims.Name, roleType: null);
        return new ClaimsPrincipal(identity);
    }

    internal static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
