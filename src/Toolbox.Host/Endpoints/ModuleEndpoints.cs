using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Endpoints;

/// <summary>Wie <see cref="ModuleRules"/>, aber was fehlt, bleibt erkennbar: Ein leeres {} soll nichts abschalten.</summary>
public sealed record ModuleRulesRequest(bool? Enabled, bool? Everyone, Guid[]? Users, string?[]? Groups);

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

        var (rules, error) = await ReadAsync(request, modules, ct);
        if (rules is null)
            return Refused(error);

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
            return Refused("Die Angabe \"modules\" fehlt.");

        var all = new Dictionary<string, ModuleRules>();
        foreach (var (id, requested) in request.Modules)
        {
            if (!modules.Knows(id))
                return Refused($"Das Modul „{id}“ gibt es nicht.");
            var (rules, error) = await ReadAsync(requested, modules, ct);
            if (rules is null)
                return Refused($"Modul „{id}“: {error}");
            all[id] = rules;
        }

        return await setup.CompleteAsync(user.Id, all, ct)
            ? Results.NoContent()
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <returns>Die geprüften Regeln ohne Doppelte, oder was daran nicht stimmt.</returns>
    private static async Task<(ModuleRules? Rules, string Error)> ReadAsync(
        ModuleRulesRequest? request, ModuleAdministration modules, CancellationToken ct)
    {
        if (request is not { Enabled: { } enabled, Everyone: { } everyone, Users: { } users, Groups: { } groups })
            return (null, "Nötig sind \"enabled\", \"everyone\", \"users\" und \"groups\".");
        if (users.Length > MaxEntries || groups.Length > MaxEntries)
            return (null, $"Erlaubt sind je höchstens {MaxEntries} Nutzer und Gruppen.");
        if (groups.Any(g => string.IsNullOrWhiteSpace(g) || g.Length > MaxGroupLength))
            return (null, $"Der Name einer Gruppe hat 1 bis {MaxGroupLength} Zeichen.");

        Guid[] distinct = [.. users.Distinct()];
        return await modules.UsersExistAsync(distinct, ct)
            ? (new ModuleRules(enabled, everyone, distinct, [.. groups.Select(g => g!).Distinct()]), "")
            : (null, "Mindestens einen dieser Nutzer gibt es nicht.");
    }

    private static IResult Refused(string detail)
        => Results.Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);
}
