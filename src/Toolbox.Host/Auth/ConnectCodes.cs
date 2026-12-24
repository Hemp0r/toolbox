using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Host.Auth;

/// <summary>Eine im Browser bestätigte Verbindung, die die Desktop-App noch abholen muss.</summary>
/// <param name="Session">Wer bestätigt hat. Beim Abholen muss diese Sitzung noch gelten.</param>
/// <param name="Challenge">Der SHA-256 des Verifiers in Base64Url (PKCE, S256).</param>
public sealed record PendingConnect(ClaimsPrincipal Session, string Challenge, string Name, DateTimeOffset ExpiresAt)
{
    public string UserId => Session.FindFirstValue(ToolboxClaims.UserId)!;
}

/// <summary>Einmalcodes für die Desktop-App, nur im Arbeitsspeicher und nur als Hash.</summary>
public sealed class ConnectCodes(TimeProvider time)
{
    // Ist die Grenze erreicht, weicht der älteste Code, zuerst der eigene. So verdrängt niemand allein die
    // Codes der anderen.
    private const int MaxCodesPerUser = 5;
    private const int MaxCodes = 100;

    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly Lock _lock = new();

    // In der Reihenfolge des Ausstellens, also läuft der erste zuerst ab.
    private readonly OrderedDictionary<string, PendingConnect> _pending = [];

    public string Create(ClaimsPrincipal session, string challenge, string name)
    {
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        lock (_lock)
        {
            var now = time.GetUtcNow();
            while (_pending.Count > 0 && _pending.GetAt(0).Value.ExpiresAt <= now)
                _pending.RemoveAt(0);

            var pending = new PendingConnect(session, challenge, name, now + Lifetime);
            var own = _pending.Where(p => p.Value.UserId == pending.UserId).Select(p => p.Key).ToList();
            if (own.Count >= MaxCodesPerUser)
                _pending.Remove(own[0]);
            else if (_pending.Count >= MaxCodes)
                _pending.RemoveAt(0);
            _pending.Add(TokenService.Hash(code), pending);
        }
        return code;
    }

    /// <summary>Danach gibt es den Code nicht mehr, auch wenn der Verifier falsch war.</summary>
    /// <returns>null, wenn der Code unbekannt oder abgelaufen ist oder der Verifier nicht passt.</returns>
    public PendingConnect? Redeem(string code, string verifier)
    {
        PendingConnect? pending;
        lock (_lock)
        {
            if (!_pending.Remove(TokenService.Hash(code), out pending))
                return null;
        }

        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
        return pending.ExpiresAt > time.GetUtcNow()
            && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(pending.Challenge))
                ? pending
                : null;
    }
}
