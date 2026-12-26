using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Ein neues Modul hält den Start der Toolbox nicht auf. Der Kern richtet es im Hintergrund ein.</summary>
public sealed class ModuleIntroductionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Toolbox_is_ready_before_its_modules()
    {
        var gate = new TaskCompletionSource();
        using var factory = new ToolboxFactory { Packages = ["probe"], WaitForModules = false };
        factory.ModuleGates["probe"] = gate.Task;

        var admin = await factory.CreateAdminClient("anna");
        Assert.Equal("Healthy", await admin.GetStringAsync("/health", Ct));
        Assert.True((await Managed(admin)).GetProperty("pending").GetBoolean());
        await using var agent = await factory.CreateMcpClient("anna", "probe", write: false);
        Assert.Empty(await agent.ListToolsAsync(cancellationToken: Ct));
        // Die Route gibt es schon, die Anfrage wartet nur.
        var early = admin.GetStringAsync("/api/probe/ping", Ct);
        await Task.Delay(100, Ct);
        Assert.False(early.IsCompleted);

        gate.SetResult();

        Assert.Equal("pong", await early);
        await Until(async () => !(await Managed(admin)).GetProperty("pending").GetBoolean());
        Assert.NotEmpty(await agent.ListToolsAsync(cancellationToken: Ct));
        Assert.Equal(1, factory.ModuleStarts);
    }

    [Fact]
    public async Task Modules_are_set_up_one_by_one()
    {
        using var factory = new ToolboxFactory { Packages = ["a", "b", "c"] };
        await using var agent = await factory.CreateMcpClient("anna", "a", write: false, "b", "c");
        var tools = await agent.ListToolsAsync(cancellationToken: Ct);
        Assert.All((string[])["a_list", "b_list", "c_list"], name => Assert.Contains(tools, tool => tool.Name == name));
        Assert.Equal(1, factory.MostModulesAtOnce);
    }

    [Fact]
    public async Task Failed_setup_is_repeated()
    {
        using var factory = new ToolboxFactory { Packages = ["probe", "zwei"] };
        TestPackages.Install(factory.ModulesDirectory, "probe", manifest: json => json.Remove("cleanupHours"));
        var data = Directory.CreateDirectory(Path.Combine(factory.ModulesDirectory, "probe", "data")).FullName;
        FakeProcess.WriteVersion(data, 9);

        var admin = await factory.CreateAdminClient("anna");
        var module = await Managed(admin);
        Assert.True(module.GetProperty("pending").GetBoolean());
        Assert.Contains("auf Stand 9", module.GetProperty("error").GetString());
        Assert.Equal("Degraded", await admin.GetStringAsync("/health", Ct));
        // Das andere Modul stört es nicht.
        await using var agent = await factory.CreateMcpClient("anna", "probe", write: false, "zwei");
        Assert.All(await agent.ListToolsAsync(cancellationToken: Ct), tool => Assert.StartsWith("zwei_", tool.Name));

        File.Delete(Path.Combine(data, "module.db"));
        await Task.Delay(200, Ct);
        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        await Until(async () => !(await Managed(admin)).GetProperty("pending").GetBoolean());
        Assert.Contains(await agent.ListToolsAsync(cancellationToken: Ct), tool => tool.Name == "probe_list");
        Assert.Equal(JsonValueKind.Null, (await Managed(admin)).GetProperty("error").ValueKind);
        Assert.Equal("Healthy", await admin.GetStringAsync("/health", Ct));
    }

    [Fact]
    public async Task Slow_setup_is_not_a_failure()
    {
        var gate = new TaskCompletionSource();
        using var factory = new ToolboxFactory { Packages = ["probe"], WaitForModules = false };
        factory.ModuleGates["probe"] = gate.Task;
        var admin = await factory.CreateAdminClient("anna");
        await Until(() => Task.FromResult(factory.ModuleMigrations == 1));

        var call = admin.GetAsync("/api/probe/ping", Ct);
        for (var i = 0; i < 40 && !call.IsCompleted; i++)
        {
            await Task.Delay(50, Ct);
            factory.Clock.Advance(TimeSpan.FromSeconds(5));
        }
        var response = await call;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter!.Delta);
        Assert.Contains("„Probe“ startet noch. Versuch es gleich noch einmal.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(JsonValueKind.Null, (await Managed(admin)).GetProperty("error").ValueKind);

        // Ohne dass die Uhr weitergeht: Der Kern wartet weiter auf denselben Start.
        gate.SetResult();
        await Until(async () => !(await Managed(admin)).GetProperty("pending").GetBoolean());
        Assert.Equal(1, factory.ModuleMigrations);
    }

    [Fact]
    public async Task Disabled_module_is_set_up_once_it_is_enabled()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], WaitForModules = false };
        var before = await factory.CreateAdminClient("anna");
        await Until(async () => !(await Managed(before)).GetProperty("pending").GetBoolean());
        await SetEnabled(before, false);
        File.Delete(Path.Combine(factory.ModulesDirectory, "probe", "packages", TestPackages.FolderName + ".json"));

        using var restarted = factory.WithWebHostBuilder(_ => { });
        var admin = restarted.CreateClient();
        (await admin.GetAsync("/test/login?name=anna", Ct)).EnsureSuccessStatusCode();
        await Task.Delay(300, Ct);
        Assert.Equal(1, factory.ModuleStarts);
        Assert.Equal("Healthy", await admin.GetStringAsync("/health", Ct));

        await SetEnabled(admin, true);
        await Until(async () => !(await Managed(admin)).GetProperty("pending").GetBoolean());
        Assert.Equal(2, factory.ModuleStarts);
    }

    [Fact]
    public async Task Module_with_bad_tools_is_switched_off()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"], WaitForModules = false, CreateModule = id => new BadTools(id) };
        var admin = await factory.CreateAdminClient("anna");
        await Until(async () => !(await Managed(admin)).GetProperty("active").GetBoolean());
        var module = await Managed(admin);
        Assert.False(module.GetProperty("pending").GetBoolean());
        Assert.Contains("fremd_list", module.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/probe/ping", Ct)).StatusCode);
        await Until(() => Task.FromResult(!factory.ModuleIsRunning("probe")));
    }

    private static async Task SetEnabled(HttpClient admin, bool enabled)
        => (await admin.PutAsJsonAsync(
            "/api/modules/probe/access", new { enabled, everyone = true, users = Array.Empty<Guid>(), groups = Array.Empty<string>() }, Ct))
            .EnsureSuccessStatusCode();

    private static async Task<JsonElement> Managed(HttpClient admin)
        => (await admin.GetFromJsonAsync<JsonElement>("/api/modules/admin", Ct))
            .GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("id").GetString() == "probe");

    private static async Task Until(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (await condition())
                return;
            await Task.Delay(10, Ct);
        }
        Assert.Fail("Nicht rechtzeitig eingetreten.");
    }

    private sealed class BadTools(string id) : IModule
    {
        public string Id => id;

        public void ConfigureServices(IServiceCollection services, IConfiguration config) => services.AddModuleDbContext<NotesDbContext>("probe");

        public void MapEndpoints(RouteGroupBuilder group) => group.MapGet("/ping", () => "pong");

        public void MapTools(ModuleTools tools) => tools.Read("fremd_list", "x", () => "x");
    }
}
