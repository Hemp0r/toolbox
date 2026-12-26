using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Module kommen und gehen, ohne dass die Toolbox neu startet.</summary>
public sealed class ModuleChangesTests : IDisposable
{
    private readonly ToolboxFactory _factory = new() { Packages = ["probe"] };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Module_added_at_runtime_answers()
    {
        var client = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/ping", Ct)).StatusCode);
        await _factory.SetModule("neu");
        Show("neu");
        Assert.Equal("pong", await client.GetStringAsync("/api/neu/ping", Ct));
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
    }

    [Fact]
    public async Task Removed_module_answers_404()
    {
        var client = await _factory.CreateSessionClient("anna");
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
        _factory.Services.GetRequiredService<ModuleIntroducer>().Hide("probe");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/probe/ping", Ct)).StatusCode);
        Show("probe");
        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
    }

    [Fact]
    public async Task Tools_follow_the_module()
    {
        var introducer = _factory.Services.GetRequiredService<ModuleIntroducer>();
        await using var agent = await _factory.CreateMcpClient("anna", "probe", write: true);
        var before = (await agent.ListToolsAsync(cancellationToken: Ct)).Count;
        Assert.NotEqual(0, before);

        // Ein zweites Mal ersetzt sie, statt sie zu verdoppeln.
        var module = _factory.Services.GetRequiredService<ModuleCatalog>().Find("probe")!.Installed!;
        introducer.Show(module, await _factory.Services.GetRequiredService<ModuleCalls>().KnownInfoAsync(module, Ct));
        Assert.Equal(before, (await agent.ListToolsAsync(cancellationToken: Ct)).Count);

        introducer.Hide("probe");
        Assert.Empty(await agent.ListToolsAsync(cancellationToken: Ct));
    }

    [Fact]
    public void Core_module_cannot_be_replaced()
    {
        _factory.CreateAnonymousClient().Dispose();
        TestPackages.Install(_factory.ModulesDirectory, "good");
        Assert.Throws<InvalidOperationException>(() => Show("good"));
        Assert.NotNull(_factory.Services.GetRequiredService<ModuleCatalog>().Find("good")!.Module);
    }

    [Fact]
    public async Task Access_rules_apply_to_a_new_module()
    {
        var client = await _factory.CreateSessionClient("anna");
        await _factory.SetModule("neu", restricted: true);
        Show("neu");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().GetAsync("/api/neu/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/neu/ping", Ct)).StatusCode);
        await _factory.SetModule("neu", restricted: true, users: [await _factory.UserId("anna")]);
        Assert.Equal("pong", await client.GetStringAsync("/api/neu/ping", Ct));
    }

    [Fact]
    public async Task Package_without_rules_belongs_to_nobody()
    {
        var admin = await _factory.CreateAdminClient("anna");
        Show("neu");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/neu/ping", Ct)).StatusCode);
        var rules = (await admin.GetFromJsonAsync<JsonElement>("/api/modules/admin", Ct)).GetProperty("modules").EnumerateArray()
            .ToDictionary(m => m.GetProperty("id").GetString()!, m => m.GetProperty("rules"));
        Assert.False(rules["neu"].GetProperty("everyone").GetBoolean());
        Assert.True(rules["neu"].GetProperty("enabled").GetBoolean());
        // Module im Kern bleiben, wie sie waren.
        Assert.True(rules["good"].GetProperty("everyone").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/good/ping", Ct)).StatusCode);
    }

    private void Show(string id)
    {
        if (!Directory.Exists(Path.Combine(_factory.ModulesDirectory, id)))
            TestPackages.Install(_factory.ModulesDirectory, id, manifest: json => json.Remove("cleanupHours"));
        var module = InstalledModules.Load(
            new ModuleStorage(_factory.ModulesDirectory, _factory.TempDirectory, Protection.None, false), NullLogger.Instance).Single(m => m.Id == id);
        _factory.Services.GetRequiredService<ModuleIntroducer>().Show(module, null);
        _factory.Services.GetRequiredService<ModuleIntroducer>().Wake();
    }
}
