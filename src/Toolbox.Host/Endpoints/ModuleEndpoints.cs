using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Endpoints;

/// <summary>Wie <see cref="ModuleRules"/>, aber was fehlt, bleibt erkennbar: Ein leeres {} soll nichts abschalten.</summary>
public sealed record ModuleRulesRequest(
    bool? Enabled, bool? Everyone, Guid[]? Users, string?[]? Groups, Dictionary<string, RoleRulesRequest?>? Roles = null);

public sealed record RoleRulesRequest(Guid[]? Users, string?[]? Groups);

public sealed record CompleteSetupRequest(Dictionary<string, ModuleRulesRequest?>? Modules);

/// <summary>Module schalten und Zugriff vergeben, nur mit Browser-Sitzung.</summary>
public static class ModuleEndpoints
{
    private const int MaxEntries = 200;
    private const int MaxGroupLength = 200;

    public static void MapModuleEndpoints(this IEndpointRouteBuilder app)
    {
        // Unter einer reservierten ID, damit kein Modul diesen Platz schon belegt.
        app.MapGet("/api/modules/admin", OverviewAsync).RequireAuthorization(AuthSetup.SessionPolicy);
        app.MapPut("/api/modules/{id}/access", SetRulesAsync).RequireAuthorization(AuthSetup.AdminPolicy);
        app.MapPost("/api/modules/setup", CompleteSetupAsync).RequireAuthorization(AuthSetup.SessionPolicy);
    }

    private static async Task<IResult> OverviewAsync(
        ICurrentUser user, Admins admins, Setup setup, ModuleAdministration modules, CancellationToken ct)
        => await admins.IsAdminAsync(user.Id, ct) || await setup.IsForAsync(user.Id, ct)
            ? Results.Ok(await modules.OverviewAsync(ct))
            : Results.StatusCode(StatusCodes.Status403Forbidden);

    private static async Task<IResult> SetRulesAsync(
        string id, ModuleRulesRequest request, ModuleAdministration modules, CancellationToken ct)
    {
        if (!modules.Knows(id))
            return Results.NotFound();

        var (rules, error) = await ReadAsync(request, modules.RolesOf(id), modules, ct);
        if (rules is null)
            return Refused(error!);

        await modules.SaveAsync(id, rules, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CompleteSetupAsync(
        CompleteSetupRequest request, ICurrentUser user, Setup setup, ModuleAdministration modules, CancellationToken ct)
    {
        // Zuerst das Recht: wer die Einrichtung nicht sieht, soll auch nichts über Nutzer erfahren.
        if (!await setup.IsForAsync(user.Id, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (request.Modules is null)
            return Refused(T($"\"modules\" is missing."));

        var all = new Dictionary<string, ModuleRules>();
        foreach (var (id, requested) in request.Modules)
        {
            if (!modules.Knows(id))
                return Refused(T($"The module “{id}” does not exist."));
            var (rules, error) = await ReadAsync(requested, modules.RolesOf(id), modules, ct);
            if (rules is null)
                return Refused(T($"Module “{id}”: {error}"));
            all[id] = rules;
        }

        return await setup.CompleteAsync(user.Id, all, ct)
            ? Results.NoContent()
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <returns>Die geprüften Regeln ohne Doppelte, oder was daran nicht stimmt.</returns>
    /// <param name="roles">Die IDs, die es bei diesem Modul gibt.</param>
    internal static async Task<(ModuleRules? Rules, Text? Error)> ReadAsync(
        ModuleRulesRequest? request, IReadOnlyList<string> roles, ModuleAdministration modules, CancellationToken ct)
    {
        if (request is not { Enabled: { } enabled, Everyone: { } everyone, Users: { } users, Groups: { } groups })
            return (null, T($"\"enabled\", \"everyone\", \"users\" and \"groups\" are required."));
        if (request.Roles?.Keys.FirstOrDefault(role => !roles.Contains(role)) is { } unknown)
            return (null, T($"This module has no role “{unknown}”."));
        if (request.Roles?.Values.Any(role => role is not { Users: not null, Groups: not null }) is true)
            return (null, T($"Every role needs \"users\" and \"groups\"."));

        // Für den Zugriff und jede Rolle gelten dieselben Grenzen.
        IEnumerable<(Guid[] Users, string?[] Groups)> lists = [(users, groups), .. request.Roles?.Values.Select(role => (role!.Users!, role.Groups!)) ?? []];
        if (lists.Any(list => list.Users.Length > MaxEntries || list.Groups.Length > MaxEntries))
            return (null, T($"At most {MaxEntries} users and groups each are allowed."));
        if (lists.SelectMany(list => list.Groups).Any(g => string.IsNullOrWhiteSpace(g) || g.Length > MaxGroupLength))
            return (null, T($"The name of a group has 1 to {MaxGroupLength} characters."));
        if (!await modules.UsersExistAsync([.. lists.SelectMany(list => list.Users).Distinct()], ct))
            return (null, T($"At least one of these users does not exist."));

        return (new ModuleRules(
            enabled, everyone, [.. users.Distinct()], Names(groups),
            request.Roles?.ToDictionary(
                role => role.Key, role => new RoleRules([.. role.Value!.Users!.Distinct()], Names(role.Value.Groups!)))), null);

        static List<string> Names(string?[] groups) => [.. groups.Select(g => g!).Distinct()];
    }

    private static IResult Refused(Text detail)
        => Results.Problem(detail: detail.ToString(), statusCode: StatusCodes.Status400BadRequest);
}
