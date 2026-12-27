using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Mcp;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;
using Toolbox.Host.Share;

namespace Toolbox.Tests;

public sealed class ModuleRoutingTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good", "anonymous", "mapthrows", "throws", "badmigration", "offen"]) { Share = true };

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ModuleInfo(string Id, bool Active, string? Error);

    [Fact]
    public async Task Session_can_call_module()
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync("/api/good/ping", Ct);

        Assert.Equal("pong", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
    }

    [Fact]
    public async Task Rejection_becomes_problem_details()
    {
        var client = await _factory.CreateSessionClient("anna");

        var plain = await client.GetAsync("/api/good/reject", Ct);
        var field = await client.GetAsync("/api/good/rejectfield", Ct);

        Assert.Equal(HttpStatusCode.Conflict, plain.StatusCode);
        Assert.Equal("application/problem+json", plain.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Testablehnung", (await Json(plain)).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, field.StatusCode);
        Assert.Equal("Testfeld", (await Json(field)).GetProperty("errors").GetProperty("title")[0].GetString());
    }

    [Theory]
    [InlineData("anonymous", "AllowAnonymous")]
    [InlineData("mapthrows", "Testfehler in MapEndpoints")]
    public async Task Module_with_AllowAnonymous_is_not_mapped(string id, string error)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync($"/api/{id}/ping", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var module = (await Modules(client)).Single(m => m.Id == id);
        Assert.False(module.Active);
        Assert.Contains(error, module.Error);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("badmigration")]
    public async Task Failed_module_is_not_mapped(string id)
    {
        var client = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/{id}/ping", Ct)).StatusCode);
    }

    [Fact]
    public async Task Modules_lists_active_and_failed_modules()
    {
        var client = await _factory.CreateSessionClient("anna");

        var modules = await Modules(client);

        Assert.Equal(["anonymous", "badmigration", "good", "mapthrows", "offen", "throws"], modules.Select(m => m.Id).Order());
        var good = modules.Single(m => m.Id == "good");
        Assert.True(good.Active);
        Assert.Null(good.Error);
    }

    /// <summary>Fehlertexte nennen Pfade und Interna des Servers.</summary>
    [Fact]
    public async Task Token_sees_no_module_errors()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");

        Assert.NotEmpty((await Modules(session)).Single(m => m.Id == "throws").Error!);
        var modules = JsonDocument.Parse(await token.GetStringAsync("/api/modules", Ct)).RootElement;

        Assert.Equal(6, modules.GetArrayLength());
        Assert.All(modules.EnumerateArray(),
            m => Assert.Equal(["active", "id"], m.EnumerateObject().Select(p => p.Name).Order()));
    }

    [Fact]
    public async Task Health_is_public_and_reports_degraded()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Health_reports_healthy_without_failures()
    {
        using var factory = new ToolboxFactory();

        var response = await factory.CreateAnonymousClient().GetAsync("/health", Ct);

        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("nameb", "Ping")]
    [InlineData("doublename", "Twice")]
    [InlineData("badconstraint", "gibtsnicht")]
    public async Task Module_with_broken_routes_is_not_mapped_and_the_rest_keeps_working(string id, string error)
    {
        using var factory = new ToolboxFactory(["good", "namea", id, "snippets"]);
        var client = await factory.CreateSessionClient("anna");

        foreach (var url in new[] { "/health", "/api/me", "/api/snippets", "/api/good/ping", "/api/namea/ping" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/{id}/ping", Ct)).StatusCode);
        var module = (await Modules(client)).Single(m => m.Id == id);
        Assert.False(module.Active);
        Assert.Contains(error, module.Error);
    }

    [Fact]
    public void Module_cannot_take_an_endpoint_name_of_the_core()
    {
        var temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        try
        {
            var catalog = ModuleCatalog.Load(
                [ModuleFolders.CreateRoot(temp, "namea")], [], [], NullLogger.Instance);
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddAuthorization();
            builder.Services.AddToolboxMcp();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(new DataDirectory(temp));
            builder.Services.AddSingleton(new GroupSettings(false, null));
            builder.Services.AddModuleProcesses(ProcessStarter.None);
            builder.Services.AddSingleton<PublicRoutes>();
            builder.Services.AddSingleton(catalog);
            using var app = builder.Build();
            app.MapGet("/core", () => "core").WithName("Ping");

            app.MapModules(catalog);

            var entry = Assert.Single(catalog.Entries);
            Assert.False(entry.IsActive);
            Assert.Contains("Ping", entry.Error?.ToString());
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Module_with_hosted_service_is_rejected_and_the_host_stays_up()
    {
        using var factory = new ToolboxFactory(["good", "hosted"]);
        var client = await factory.CreateSessionClient("anna");
        await Task.Delay(200, Ct);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/good/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/hosted/ping", Ct)).StatusCode);
        var module = (await Modules(client)).Single(m => m.Id == "hosted");
        Assert.Contains("ICleanupTask", module.Error);
    }

    [Fact]
    public async Task Unreadable_module_path_is_listed_and_does_not_stop_the_start()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix-Rechte");
        using var folder = new UnreadableFolder();
        using var factory = new ToolboxFactory();
        factory.Settings["Modules:Paths:1"] = folder.Path;
        var client = await factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/good/ping", Ct)).StatusCode);
        Assert.Equal("Degraded", await client.GetStringAsync("/health", Ct));
        var module = (await Modules(client)).Single(m => m.Id == folder.Path);
        Assert.False(module.Active);
        Assert.NotEmpty(module.Error!);
    }

    [Fact]
    public void Only_these_routes_are_anonymous()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        var anonymous = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => ((RouteEndpoint)e).RoutePattern.RawText)
            .Order();

        // Bei "/m-files" ersetzt ein Ticket die Anmeldung, siehe ModulePageTests.
        Assert.Equal(["/api/connect/token", "/health", "/login", "/m-files/{ticket}/{**path}"], anonymous);
    }

    private static Task<JsonElement> Json(HttpResponseMessage response)
        => response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private static async Task<ModuleInfo[]> Modules(HttpClient client)
        => (await client.GetFromJsonAsync<ModuleInfo[]>("/api/modules", Ct))!;
}
