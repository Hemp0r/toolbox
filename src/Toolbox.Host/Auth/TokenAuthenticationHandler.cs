using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Toolbox.Host.Mcp;

namespace Toolbox.Host.Auth;

/// <summary>Anmeldung von Skripten über "Authorization: Bearer".</summary>
public sealed class TokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TokenService tokens,
    FailedTokenLimiter limiter)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "token";

    private const string Bearer = "Bearer";

    private bool _limited;

    /// <summary>
    /// Die einzige Stelle, die über Bearer entscheidet: solche Anfragen überspringen die Herkunftsprüfung
    /// und werden deshalb nie über das Cookie angemeldet.
    /// </summary>
    public static bool IsBearerRequest(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        // "Bearer" ohne Wert bleibt übrig, wenn ein Skript eine leere Variable einsetzt.
        return header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase)
            && (header.Length == Bearer.Length || header[Bearer.Length] == ' ');
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!IsBearerRequest(Request))
            return AuthenticateResult.NoResult();

        var address = Context.Connection.RemoteIpAddress;
        // Vor dem Nachsehen, sonst ließe sich trotz Sperre weiter raten.
        if (_limited = limiter.IsBlocked(address))
            return AuthenticateResult.Fail("Zu viele Fehlversuche.");

        var secret = Request.Headers.Authorization.ToString()[Bearer.Length..].Trim();
        var principal = await tokens.AuthenticateAsync(secret, McpGate.IsMcpRequest(Context), Context.RequestAborted);
        if (principal is not null)
            return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));

        limiter.RecordFailure(address);
        return AuthenticateResult.Fail("Ungültiges Token.");
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        await HandleAuthenticateOnceSafeAsync();
        if (_limited)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.Append(HeaderNames.WWWAuthenticate, Bearer);
    }
}
