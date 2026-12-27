using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Rollen, die ein Modul mitbringt und ein Admin vergibt.</summary>
public sealed class ModuleRolesTests : IDisposable
{
    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly ToolboxFactory _factory = new()
    {
        Packages = ["probe"], Manifest = json => json["roles"] = Roles("viewer", "editor"), Settings = { ["Auth:Groups"] = "true" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_zips, recursive: true);
    }

    [Fact]
    public async Task Users_and_groups_get_their_roles()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var bert = await _factory.CreateSessionClient("bert");
        var carl = await _factory.CreateSessionClient("carl", "familie");
        await Save(admin, new
        {
            editor = new { users = new[] { await _factory.UserId("bert") }, groups = new[] { "familie" } },
            viewer = new { users = new[] { await _factory.UserId("bert") }, groups = Array.Empty<string>() },
        });

        Assert.Equal(("", false), await RolesOf(admin));
        // In der Reihenfolge des Manifests.
        Assert.Equal(("viewer,editor", true), await RolesOf(bert));
        Assert.Equal(("editor", true), await RolesOf(carl));

        // Dieselben mit Token und als Agent.
        Assert.Equal(("viewer,editor", true), await RolesOf(await _factory.CreateTokenClient("bert", "probe")));
        await using var agent = await _factory.CreateMcpClient("bert", "probe", write: false);
        Assert.Contains("true", JsonSerializer.Serialize((await agent.CallToolAsync("probe_editor", cancellationToken: Ct)).Content));
        await using var other = await _factory.CreateMcpClient("anna", "probe", write: false);
        Assert.Contains("false", JsonSerializer.Serialize((await other.CallToolAsync("probe_editor", cancellationToken: Ct)).Content));

        // Fehlen die Rollen in der Anfrage, bleiben sie. Leer nimmt sie weg.
        await Save(admin, null);
        Assert.Equal(("viewer,editor", true), await RolesOf(bert));
        await Save(admin, new { });
        Assert.Equal(("", false), await RolesOf(bert));
    }

    [Fact]
    public async Task Role_gives_no_access()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var bert = await _factory.CreateSessionClient("bert");
        await Save(admin, new { editor = new { users = new[] { await _factory.UserId("bert") }, groups = Array.Empty<string>() } }, false);

        Assert.Equal(HttpStatusCode.Forbidden, (await bert.GetAsync("/api/probe/whoami", Ct)).StatusCode);
    }

    [Fact]
    public async Task Groups_count_only_when_they_are_on()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], Manifest = json => json["roles"] = Roles("editor") };
        var admin = await factory.CreateAdminClient("anna");
        await factory.WithDatabase(async db =>
        {
            (await db.Users.SingleAsync(Ct)).Groups = ["familie"];
            await db.SaveChangesAsync(Ct);
        });
        await Save(admin, new { editor = new { users = Array.Empty<Guid>(), groups = new[] { "familie" } } });

        Assert.Equal(("", false), await RolesOf(admin));
    }

    [Theory]
    [InlineData("""{"chef":{"users":[],"groups":[]}}""")]
    [InlineData("""{"editor":null}""")]
    [InlineData("""{"editor":{"users":[]}}""")]
    [InlineData("""{"editor":{"users":[],"groups":[""]}}""")]
    [InlineData("""{"editor":{"users":["0190a000-0000-7000-8000-000000000000"],"groups":[]}}""")]
    public async Task Bad_roles_are_refused(string roles)
    {
        var admin = await _factory.CreateAdminClient("anna");
        var response = await admin.PutAsync("/api/modules/probe/access", new StringContent(
            $$"""{"enabled":true,"everyone":true,"users":[],"groups":[],"roles":{{roles}}}""",
            System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await _factory.WithDatabase(async db => Assert.False(await db.Roles.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Role_that_falls_away_is_forgotten()
    {
        var admin = await _factory.CreateAdminClient("anna");
        var id = await _factory.UserId("anna");
        var both = new { users = new[] { id }, groups = Array.Empty<string>() };
        await Save(admin, new { editor = both, viewer = both });

        await Update("1.1.0", "viewer", "boss");
        Assert.Equal(("viewer", false), await RolesOf(admin));
        await _factory.WithDatabase(async db => Assert.Equal(["viewer"], await db.Roles.Select(r => r.Role).ToListAsync(Ct)));

        // Käme sie wieder, hätte sie erst einmal niemand. Auch dann nicht, wenn der Server vor dem Löschen starb.
        await _factory.WithDatabase(async db =>
        {
            db.Roles.Add(new ModuleRoleGrant { ModuleId = "probe", Role = "editor", Kind = GrantKind.User, Subject = $"{id:D}" });
            await db.SaveChangesAsync(Ct);
        });
        Assert.Equal(("viewer", false), await RolesOf(admin));
        await Update("1.2.0", "viewer", "editor");
        Assert.Equal(("viewer", false), await RolesOf(admin));
    }

    [Fact]
    public async Task Removing_all_data_forgets_the_roles()
    {
        var admin = await _factory.CreateAdminClient("anna");
        await Save(admin, new { editor = new { users = Array.Empty<Guid>(), groups = new[] { "familie" } } });
        var installer = _factory.Services.GetRequiredService<ModuleInstaller>();

        Assert.Null((await installer.Remove("probe", false, new JobOwner("anna"))).Error);
        var left = Assert.Single((await admin.GetFromJsonAsync<ModuleOverview>("/api/modules/admin", Ct))!.Leftovers);
        Assert.Equal(["familie"], left.Rules.Roles!["editor"].Groups);
        Assert.Null((await installer.DeleteData("probe", new JobOwner("anna"))).Error);
        await _factory.WithDatabase(async db => Assert.False(await db.Roles.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Module_without_roles_costs_no_query()
    {
        using var core = new ToolboxFactory { Packages = ["probe"] };
        await core.CreateSessionClient("anna");
        var module = core.Services.GetRequiredService<ModuleCatalog>().Find("probe")!.Installed!;
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ToolboxClaims.UserId, $"{Guid.NewGuid():D}")]));

        // Ohne Datenbank fiele jede Abfrage auf.
        Assert.Equal("", await new ModuleRoles(new NoScopes(), new GroupSettings(true, null)).HeaderAsync(user, module, Ct));
    }

    private static JsonArray Roles(params string[] ids)
        => [.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["name"] = id, ["description"] = "Test" })];

    private static async Task Save(HttpClient admin, object? roles, bool everyone = true)
        => (await admin.PutAsJsonAsync("/api/modules/probe/access",
            new { enabled = true, everyone, users = Array.Empty<Guid>(), groups = Array.Empty<string>(), roles }, Ct)).EnsureSuccessStatusCode();

    private static async Task<(string Header, bool Editor)> RolesOf(HttpClient client)
    {
        var me = (await client.GetFromJsonAsync<WhoAmI>("/api/probe/whoami", Ct))!;
        return (me.Headers.GetValueOrDefault("Toolbox-Roles", ""), me.Editor);
    }

    private async Task Update(string version, params string[] roles)
    {
        var package = await _factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(_zips, "probe", version, manifest: json => json["roles"] = Roles(roles)), PackageSource.Image, NetworkReach.Anywhere, Ct);
        Assert.Null((await _factory.Services.GetRequiredService<ModuleInstaller>().Update(package, new JobOwner("anna"))).Error);
    }

    private sealed class NoScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("Hier darf niemand fragen.");
    }
}
