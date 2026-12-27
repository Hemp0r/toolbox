using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Endpoints;

/// <param name="Challenge">Der SHA-256 des Verifiers in Base64Url (PKCE, nur S256).</param>
/// <param name="Name">Der Name des Rechners.</param>
public sealed record ConnectRequest(string Challenge, string Name);

public sealed record ConnectCode(string Code);

public sealed record RedeemCodeRequest(string Code, string Verifier);

/// <summary>
/// Verbindet die Desktop-App über den Browser, wie OAuth für native Apps (RFC 8252): Die Seite /connect holt
/// nach dem Klick einen Einmalcode, und die App tauscht ihn mit ihrem Verifier gegen ein Token.
/// </summary>
public static class ConnectEndpoints
{
    private const string Module = "snippets";
    private const int MaxNameLength = 80;
    private const int ChallengeLength = 43;

    // Reichlich für Code und Verifier. Mehr muss hier niemand ohne Anmeldung schicken dürfen.
    private const int MaxRequestBytes = 4096;

    public static void MapConnectEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/connect", CreateCodeAsync).RequireAuthorization(AuthSetup.SessionPolicy);
        app.MapPost("/api/connect/token", RedeemAsync)
            .AllowAnonymous()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes));
    }

    private static async Task<IResult> CreateCodeAsync(
        ConnectRequest request, ClaimsPrincipal session, ICurrentUser user, ConnectCodes codes, ModuleCatalog catalog,
        ModuleAccess access, CancellationToken ct)
    {
        if (!catalog.Entries.Any(e => e.Id == Module && e.IsActive)
            || !(await access.UsableAsync(user.Id, ct)).Contains(Module))
            return Refused(T($"The module “{Module}” is not active."));
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > MaxNameLength
            // Unsichtbare Zeichen könnten den Namen anders aussehen lassen, als er ist.
            || request.Name.EnumerateRunes().Any(
                r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format))
            return Refused(T($"The name of the computer is missing, is longer than {MaxNameLength} characters or contains invisible characters."));
        // Die Länge schließt aus, was der Decoder sonst duldet: Leerraum und Füllzeichen.
        if (request.Challenge is not { Length: ChallengeLength } || !Base64Url.IsValid(request.Challenge, out var bytes)
            || bytes != 32)
            return Refused(T($"The challenge is not a SHA-256 in Base64Url."));

        return Results.Ok(new ConnectCode(codes.Create(session, request.Challenge, request.Name)));
    }

    private static async Task<IResult> RedeemAsync(
        RedeemCodeRequest request, HttpContext context, ConnectCodes codes, UserSessions sessions,
        TokenService tokens, FailedTokenLimiter limiter, CancellationToken ct)
    {
        var address = context.Connection.RemoteIpAddress;
        // Vor dem Nachsehen, sonst ließe sich trotz Sperre weiter raten.
        if (limiter.IsBlocked(address))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);

        // Aus JSON kann trotz der Typen auch null ankommen.
        if (codes.Redeem(request.Code ?? "", request.Verifier ?? "") is not { } pending
            || !await sessions.IsValidAsync(pending.Session, ct))
        {
            limiter.RecordFailure(address);
            return Refused(T($"The code is invalid or has expired. Start connecting again in the desktop app."));
        }

        return Results.Ok(await tokens.CreateAsync(
            Guid.Parse(pending.UserId),
            $"Desktop-App ({pending.Name})",
            [Module],
            TimeSpan.FromDays(TokenEndpoints.DefaultDays),
            TokenAccess.Api,
            ct));
    }

    private static IResult Refused(Text detail)
        => Results.Problem(detail: detail.ToString(), statusCode: StatusCodes.Status400BadRequest);
}
