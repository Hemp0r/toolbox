using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Data;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <param name="Everyone">Alle dürfen es benutzen; die Listen bleiben für später gespeichert.</param>
/// <param name="Roles">Wer welche Rolle hat, je ID. Beim Speichern heißt null: unverändert.</param>
public sealed record ModuleRules(
    bool Enabled, bool Everyone, IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups,
    IReadOnlyDictionary<string, RoleRules>? Roles = null);

public sealed record RoleRules(IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups);

/// <param name="Pending">Neu und noch nicht eingerichtet. KI-Agenten sehen seine Werkzeuge noch nicht.</param>
/// <param name="Package">null, wenn das Modul im Kern läuft.</param>
public sealed record ManagedModule(
    string Id, bool Active, Text? Error, ModuleRules Rules, bool Pending = false, PackageView? Package = null);

/// <summary>Ein entferntes Modul, dessen Daten und Regeln noch da sind.</summary>
/// <param name="Size">Daten und Sicherungen, in Bytes.</param>
public sealed record ModuleLeftover(string Id, long Size, ModuleRules Rules);

public sealed record KnownUser(Guid Id, string Name, bool Disabled);

/// <param name="Contract">Diese Version des Vertrags versteht der Kern.</param>
/// <param name="Installable">Pakete im Image, die noch nicht installiert sind.</param>
/// <param name="Job">Der laufende oder letzte Auftrag seit dem Start.</param>
/// <param name="Catalog">Der Katalog der Toolbox und die eingetragenen Repositories.</param>
public sealed record ModuleOverview(
    IReadOnlyList<ManagedModule> Modules, IReadOnlyList<KnownUser> Users, IReadOnlyList<string> Groups, bool GroupsEnabled,
    string Contract, Protection Protection, bool AllowUpload, IReadOnlyList<PackagePreview> Installable,
    IReadOnlyList<ModuleLeftover> Leftovers, InstallJob? Job, CatalogView Catalog);

/// <summary>Liest und ändert, welche Module laufen und wer sie benutzen darf. Wer das darf, prüfen die Routen.</summary>
public sealed class ModuleAdministration(
    CoreDbContext db, ModuleCatalog catalog, GroupSettings settings, ICurrentUser user, ModuleProcesses processes,
    ModuleIntroducer introducer, PackageViews packages, CatalogViews offers, ILogger<ModuleAdministration> logger)
{
    // Ein nicht lesbarer Modulpfad steht auch im Katalog, ist aber kein Modul.
    private IEnumerable<ModuleEntry> Modules => catalog.Entries.Where(e => !Path.IsPathRooted(e.Id));

    public bool Knows(string moduleId) => Modules.Any(e => e.Id == moduleId);

    /// <summary>Die IDs der Rollen, die es bei diesem Modul gerade gibt.</summary>
    public IReadOnlyList<string> RolesOf(string moduleId)
        => [.. catalog.Find(moduleId)?.Installed?.Manifest?.Roles.Select(role => role.Id) ?? []];

    public async Task<ModuleOverview> OverviewAsync(CancellationToken ct)
    {
        var changed = await db.Modules.AsNoTracking().ToDictionaryAsync(m => m.ModuleId, ct);
        var grants = await db.Grants.AsNoTracking().ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().ToListAsync(ct);
        var users = await db.Users.AsNoTracking().ToListAsync(ct);

        return new ModuleOverview(
            [.. Modules.OrderBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => (Entry: e, Broken: processes.StateOf(e.Id) == ModuleState.Broken))
                .Select(m => new ManagedModule(
                    m.Entry.Id, m.Entry.IsActive && !m.Broken,
                    m.Broken ? processes.ErrorOf(m.Entry.Id) : m.Entry.Error ?? m.Entry.SetupError,
                    // Ein Paket ohne Eintrag gehört niemandem, siehe ModuleAccess.
                    RulesOf(m.Entry.Id, withoutEntry: m.Entry.Installed is null, RolesOf(m.Entry.Id)), m.Entry.Pending,
                    m.Entry.Installed is { } installed ? packages.Describe(installed) : null))],
            [.. users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(u => u.Id)
                .Select(u => new KnownUser(u.Id, u.Name, u.Disabled))],
            [.. users.SelectMany(u => u.Groups)
                .Concat(grants.Where(g => g.Kind == GrantKind.Group).Select(g => g.Subject))
                .Concat(roles.Where(g => g.Kind == GrantKind.Group).Select(g => g.Subject))
                .Distinct().Order(StringComparer.CurrentCultureIgnoreCase)],
            settings.Enabled,
            ContractVersion.Current.ToString(), packages.Protection, packages.AllowUpload, packages.Installable(),
            [.. packages.Leftovers().Select(left => new ModuleLeftover(left.Id, left.Size, RulesOf(
                left.Id, withoutEntry: false, [.. roles.Where(g => g.ModuleId == left.Id).Select(g => g.Role).Distinct()])))],
            packages.Job, offers.Describe());

        ModuleRules RulesOf(string id, bool withoutEntry, IReadOnlyList<string> roleIds)
        {
            var own = grants.Where(g => g.ModuleId == id).ToLookup(g => g.Kind, g => g.Subject);
            var module = changed.GetValueOrDefault(id);
            return new ModuleRules(
                module is not { Disabled: true },
                module is { Restricted: false } || module is null && withoutEntry,
                UsersIn(own), GroupsIn(own),
                roleIds is [] ? null : roleIds.ToDictionary(role => role, role =>
                {
                    var holders = roles.Where(g => g.ModuleId == id && g.Role == role).ToLookup(g => g.Kind, g => g.Subject);
                    return new RoleRules(UsersIn(holders), GroupsIn(holders));
                }));
        }

        static List<Guid> UsersIn(ILookup<GrantKind, string> subjects) => [.. subjects[GrantKind.User].Select(Guid.Parse).Order()];

        static List<string> GroupsIn(ILookup<GrantKind, string> subjects)
            => [.. subjects[GrantKind.Group].Order(StringComparer.CurrentCultureIgnoreCase)];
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
        await db.Roles.Where(g => g.ModuleId == moduleId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Löscht die Zuordnung aller anderen Rollen. Käme eine später wieder, hätte sie zuerst niemand.</summary>
    public Task KeepRolesAsync(string moduleId, IReadOnlyList<string> roles, CancellationToken ct)
        => db.Roles.Where(g => g.ModuleId == moduleId && !roles.Contains(g.Role)).ExecuteDeleteAsync(ct);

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
        if (rules.Roles is { } roles)
        {
            await db.Roles.Where(g => g.ModuleId == moduleId).ExecuteDeleteAsync(ct);
            foreach (var (role, holders) in roles)
            {
                db.Roles.AddRange(holders.Users.Select(id =>
                    new ModuleRoleGrant { ModuleId = moduleId, Role = role, Kind = GrantKind.User, Subject = id.ToString("D") }));
                db.Roles.AddRange(holders.Groups.Select(group =>
                    new ModuleRoleGrant { ModuleId = moduleId, Role = role, Kind = GrantKind.Group, Subject = group }));
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Was nach dem Speichern noch zu tun ist: ins Log schreiben, den Prozess eines abgeschalteten Moduls beenden
    /// und ein neues, eben eingeschaltetes einrichten.</summary>
    public void Finish(string moduleId, ModuleRules rules)
    {
        logger.LogInformation(
            "Module {ModuleId} changed by {UserName} ({UserId}), enabled: {Enabled}, everyone: {Everyone}, users: {Users}, groups: {Groups}, roles: {Roles}",
            moduleId, user.Name, user.Id, rules.Enabled, rules.Everyone, rules.Users, rules.Groups,
            rules.Roles?.Select(role => $"{role.Key}: {string.Join(", ", [.. role.Value.Users, .. role.Value.Groups])}"));
        // Auch für die, die gerade auf den Start warten: Sie weckten es sonst wieder.
        processes.SetEnabled(moduleId, rules.Enabled);
        if (rules.Enabled)
            introducer.Wake();
    }
}
