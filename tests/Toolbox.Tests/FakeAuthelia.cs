using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Toolbox.Tests;

/// <summary>So viel OpenID Provider, wie der Code Flow braucht. Läuft als Backchannel-Handler.</summary>
public sealed class FakeAuthelia : HttpMessageHandler
{
    public const string Issuer = "https://authelia.test";
    public const string ClientId = "toolbox";
    public const string ClientSecret = "test-client-secret";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test" };

    public bool Down { get; set; }

    /// <summary>Nimmt Anfragen an und antwortet nie.</summary>
    public bool Hangs { get; set; }

    public string Subject { get; set; } = "sub-anna";

    public string Username { get; set; } = "anna";

    /// <summary>Die Nonce aus der Anmeldeanfrage, die im ID-Token zurückkommt.</summary>
    public string? Nonce { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Hangs)
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        if (Down)
            throw new HttpRequestException("Verbindung abgelehnt");

        return request.RequestUri!.AbsolutePath switch
        {
            "/.well-known/openid-configuration" => Json(new
            {
                issuer = Issuer,
                authorization_endpoint = $"{Issuer}/authorize",
                token_endpoint = $"{Issuer}/token",
                userinfo_endpoint = $"{Issuer}/userinfo",
                jwks_uri = $"{Issuer}/jwks",
            }),
            "/jwks" => Json(new { keys = new[] { PublicKey() } }),
            "/token" => Json(new { access_token = "test-access-token", token_type = "Bearer", id_token = IdToken() }),
            // Wie Authelia: preferred_username steht nur im UserInfo, nicht im ID-Token.
            "/userinfo" => Json(new { sub = Subject, preferred_username = Username }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private object PublicKey()
    {
        var parameters = _key.Rsa.ExportParameters(false);
        return new
        {
            kty = "RSA",
            use = "sig",
            alg = "RS256",
            kid = _key.KeyId,
            n = Base64UrlEncoder.Encode(parameters.Modulus),
            e = Base64UrlEncoder.Encode(parameters.Exponent),
        };
    }

    private string IdToken() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = Issuer,
        Audience = ClientId,
        Claims = new Dictionary<string, object> { ["sub"] = Subject, ["nonce"] = Nonce! },
        IssuedAt = DateTime.UtcNow,
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
    });

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
