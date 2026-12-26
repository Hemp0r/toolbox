using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <param name="Everyone">Alle dürfen es benutzen; die Listen bleiben für später gespeichert.</param>
public sealed record ModuleRules(bool Enabled, bool Everyone, IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups);

/// <param name="Pending">Neu und noch nicht eingerichtet. KI-Agenten sehen seine Werkzeuge noch nicht.</param>
public sealed record ManagedModule(string Id, bool Active, string? Error, ModuleRules Rules, bool Pending = false);

public sealed record KnownUser(Guid Id, string Name, bool Disabled);

public sealed record ModuleOverview(
    IReadOnlyList<ManagedModule> Modules, IReadOnlyList<KnownUser> Users, IReadOnlyList<string> Groups, bool GroupsEnabled);

/// <summary>Liest und ändert, welche Module laufen und wer sie benutzen darf. Wer das darf, prüfen die Routen.</summary>
public sealed class ModuleAdministration(
    CoreDbContext db, ModuleCatalog catalog, GroupSettings settings, ICurrentUser user, ModuleProcesses processes,
    ModuleIntroducer introducer, ILogger<ModuleAdministration> logger)
{
    // Ein nicht lesbarer Modulpfad steht auch im Katalog, ist aber kein Modul.
    private IEnumerable<ModuleEntry> Modules => catalog.Entries.Where(e => !Path.IsPathRooted(e.Id));

    public bool Knows(string moduleId) => Modules.Any(e => e.Id == moduleId);

    public async Task<ModuleOverview> OverviewAsync(CancellationToken ct)
    {
        var changed = await db.Modules.AsNoTracking().ToDictionaryAsync(m => m.ModuleId, ct);
        var grants = await db.Grants.AsNoTracking().ToListAsync(ct);
        var users = await db.Users.AsNoTracking().ToListAsync(ct);

        return new ModuleOverview(
            [.. Modules.OrderBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => processes.StateOf(e.Id) == ModuleState.Broken
                    ? new ManagedModule(e.Id, false, processes.ErrorOf(e.Id), RulesOf(e.Id), e.Pending)
                    : new ManagedModule(e.Id, e.IsActive, e.Error ?? e.SetupError, RulesOf(e.Id), e.Pending))],
            [.. users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(u => u.Id)
                .Select(u => new KnownUser(u.Id, u.Name, u.Disabled))],
            [.. users.SelectMany(u => u.Groups)
                .Concat(grants.Where(g => g.Kind == GrantKind.Group).Select(g => g.Subject))
                .Distinct().Order(StringComparer.CurrentCultureIgnoreCase)],
            settings.Enabled);

        ModuleRules RulesOf(string id)
        {
            var own = grants.Where(g => g.ModuleId == id).ToLookup(g => g.Kind, g => g.Subject);
            var module = changed.GetValueOrDefault(id);
            return new ModuleRules(
                module is not { Disabled: true },
                // Ein Paket ohne Eintrag gehört niemandem, siehe ModuleAccess.
                module is { Restricted: false } || module is null && catalog.Find(id) is not { Installed: not null },
                [.. own[GrantKind.User].Select(Guid.Parse).Order()],
                [.. own[GrantKind.Group].Order(StringComparer.CurrentCultureIgnoreCase)]);
        }
    }

    public async Task<bool> UsersExistAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => await db.Users.CountAsync(u => ids.Contains(u.Id), ct) == ids.Count;

    public async Task SaveAsync(string moduleId, ModuleRules rules, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ApplyAsync(moduleId, rules, ct);
        await transaction.CommitAsync(ct);
        Finish(moduleId, rules);
    }

    /// <summary>Speichert die Regeln eines Moduls, das noch nicht läuft. Um alles Weitere kümmert sich der Installer.</summary>
    public async Task SaveQuietlyAsync(string moduleId, ModuleRules rules, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ApplyAsync(moduleId, rules, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Vergisst alle Regeln eines entfernten Moduls.</summary>
    public async Task ForgetAsync(string moduleId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Modules.Where(m => m.ModuleId == moduleId).ExecuteDeleteAsync(ct);
        await db.Grants.Where(g => g.ModuleId == moduleId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Ersetzt die Regeln ganz. Erwartet eine offene Transaktion; danach gehört <see cref="Finish"/> dazu.</summary>
    public async Task ApplyAsync(string moduleId, ModuleRules rules, CancellationToken ct)
    {
        await db.Modules.Where(m => m.ModuleId == moduleId).ExecuteDeleteAsync(ct);
        await db.Grants.Where(g => g.ModuleId == moduleId).ExecuteDeleteAsync(ct);
        db.Modules.Add(new ModuleSetting
        {
            ModuleId = moduleId,
            Disabled = !rules.Enabled,
            Restricted = !rules.Everyone,
        });
        db.Grants.AddRange(rules.Users.Select(id =>
            new ModuleGrant { ModuleId = moduleId, Kind = GrantKind.User, Subject = id.ToString("D") }));
        db.Grants.AddRange(rules.Groups.Select(group =>
            new ModuleGrant { ModuleId = moduleId, Kind = GrantKind.Group, Subject = group }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Was nach dem Speichern noch zu tun ist: ins Log schreiben den Prozess eines abgeschalteten Moduls beenden
    /// und ein neues, eben eingeschaltetes einrichten.</summary>
    public void Finish(string moduleId, ModuleRules rules)
    {
        logger.LogInformation(
            "Modul {ModuleId} geändert von {UserName} ({UserId}), an: {Enabled}, alle: {Everyone}, "
                + "Nutzer: {Users}, Gruppen: {Groups}",
            moduleId, user.Name, user.Id, rules.Enabled, rules.Everyone, rules.Users, rules.Groups);
        // Auch für die, die gerade auf den Start warten: Sie weckten es sonst wieder.
        processes.SetEnabled(moduleId, rules.Enabled);
        if (rules.Enabled)
            introducer.Wake();
    }
}
