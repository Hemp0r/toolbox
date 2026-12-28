using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Toolbox.Tests;

/// <summary>So viel OpenID Provider, wie der Code Flow braucht. Läuft als Backchannel-Handler.</summary>
public sealed class FakeAuthelia : HttpMessageHandler
{
    public const string Issuer = "https://authelia.test";
    public const string ClientId = "toolbox";
    public const string ClientSecret = "test-client-secret";

    // RSA.Create berechnet den Schlüssel erst, wenn ihn jemand braucht. Das geschähe sonst während der ersten Anmeldung an jedem Kern
    // und zählte zu den 5 Sekunden, die der Kern auf Authelia wartet. Auf einem ausgelasteten Rechner reichten sie manchmal nicht.
    private static readonly RsaSecurityKey SharedKey = new(CreateKey()) { KeyId = "test" };

    // Hier und nicht erst bei der Anfrage: So steht der Schlüssel fest, bevor der Kern startet.
    private readonly RsaSecurityKey _key = SharedKey;

    /// <summary>Alle Anfragen der Toolbox, auch die ohne Antwort.</summary>
    public int Requests => _requests;

    private int _requests;

    public bool Down { get; set; }

    /// <summary>Nimmt Anfragen an und antwortet nie.</summary>
    public bool Hangs { get; set; }

    public string Subject { get; set; } = "sub-anna";

    public string Username { get; set; } = "anna";

    /// <summary>Was unter "groups" im UserInfo steht: Liste, Text oder null für keine Angabe.</summary>
    public object? Groups { get; set; }

    /// <summary>Bietet wie Authelia Pushed Authorization Requests an; vor der ersten Anfrage setzen.</summary>
    public bool OffersPar { get; set; }

    /// <summary>Nur der PAR-Endpunkt antwortet mit einem Serverfehler.</summary>
    public bool ParBroken { get; set; }

    /// <summary>Was die letzte Anmeldung an den PAR-Endpunkt geschickt hat.</summary>
    public Dictionary<string, string> Pushed { get; private set; } = [];

    /// <summary>Die Nonce aus der Anmeldeanfrage, die im ID-Token zurückkommt.</summary>
    public string? Nonce { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _requests);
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
                pushed_authorization_request_endpoint = OffersPar ? $"{Issuer}/par" : null,
            }),
            "/par" => await Par(request, ct),
            "/jwks" => Json(new { keys = new[] { PublicKey() } }),
            "/token" => Json(new { access_token = "test-access-token", token_type = "Bearer", id_token = IdToken() }),
            // Wie Authelia: preferred_username steht nur im UserInfo, nicht im ID-Token.
            "/userinfo" => Json(Groups is null
                ? new { sub = Subject, preferred_username = Username }
                : new { sub = Subject, preferred_username = Username, groups = Groups }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private async Task<HttpResponseMessage> Par(HttpRequestMessage request, CancellationToken ct)
    {
        if (ParBroken)
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
        Pushed = form.ToDictionary(p => p.Key, p => p.Value.ToString());
        return Pushed.GetValueOrDefault("client_secret") == ClientSecret
            ? Json(new { request_uri = "urn:ietf:params:oauth:request_uri:test", expires_in = 60 },
                HttpStatusCode.Created)
            : Json(new { error = "invalid_client", error_description = "Client authentication failed." },
                HttpStatusCode.Unauthorized);
    }

    private object PublicKey()
    {
        var parameters = _key.Parameters;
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

    private static RSAParameters CreateKey()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportParameters(includePrivateParameters: true);
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
