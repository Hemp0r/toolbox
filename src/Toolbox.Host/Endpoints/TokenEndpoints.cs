using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Mcp;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Endpoints;

public sealed record McpInfo(bool Enabled, int Port);

/// <summary>Verwaltung der eigenen API-Tokens, nur mit Browser-Sitzung.</summary>
public static class TokenEndpoints
{
    public const int DefaultDays = 90;
    private const int MaxDays = 365;
    private const int MaxNameLength = 100;

    public static void MapTokenEndpoints(this IEndpointRouteBuilder app)
    {
        var tokens = app.MapGroup("/api/tokens").RequireAuthorization(AuthSetup.SessionPolicy);

        tokens.MapGet("/", (ICurrentUser user, TokenService service, CancellationToken ct)
            => service.ListAsync(user.Id, ct));
        tokens.MapPost("/", CreateAsync);
        // Für die Seite: wohin sich ein Agent verbindet.
        tokens.MapGet("/agents", (McpSettings mcp) => new McpInfo(mcp.Enabled, mcp.Port));
        tokens.MapDelete("/{id:guid}", async (Guid id, ICurrentUser user, TokenService service, CancellationToken ct)
            => await service.DeleteAsync(user.Id, id, ct) ? Results.NoContent() : Results.NotFound());
    }

    private static async Task<IResult> CreateAsync(
        CreateTokenRequest request, ICurrentUser user, TokenService service, ModuleCatalog catalog,
        ModuleAccess access, CancellationToken ct)
    {
        var usable = await access.UsableAsync(user.Id, ct);
        var errors = Validate(
            request, catalog.Entries.Where(e => e.IsActive && usable.Contains(e.Id)).Select(e => e.Id).ToHashSet());
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var created = await service.CreateAsync(
            user.Id,
            request.Name,
            [.. request.Modules.Distinct()],
            TimeSpan.FromDays(request.ExpiresInDays ?? DefaultDays),
            request.Access,
            ct);
        return Results.Created($"/api/tokens/{created.Id}", created);
    }

    // Aus JSON kann trotz der Typen auch null ankommen.
    private static Dictionary<string, string[]> Validate(CreateTokenRequest request, HashSet<string> modules)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.Name))
            errors["name"] = [T($"A name is required.").ToString()];
        else if (request.Name.Length > MaxNameLength)
            errors["name"] = [T($"At most {MaxNameLength} characters are allowed.").ToString()];

        if (request.Modules is not { Length: > 0 } || !request.Modules.All(modules.Contains))
            errors["modules"] = [T($"At least one of these modules is required: {string.Join(", ", modules)}.").ToString()];

        if (request.ExpiresInDays is < 1 or > MaxDays)
            errors["expiresInDays"] = [T($"1 to {MaxDays} days are allowed.").ToString()];

        return errors;
    }
}
