using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Toolbox.Tests;

public sealed class ModuleRoutingTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good", "anonymous", "mapthrows", "throws", "badmigration"]);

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

        Assert.Equal(["anonymous", "badmigration", "good", "mapthrows", "throws"], modules.Select(m => m.Id).Order());
        var good = modules.Single(m => m.Id == "good");
        Assert.True(good.Active);
        Assert.Null(good.Error);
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

    [Fact]
    public void Only_health_and_login_are_anonymous()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        var anonymous = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => ((RouteEndpoint)e).RoutePattern.RawText)
            .Order();

        Assert.Equal(["/health", "/login"], anonymous);
    }

    private static async Task<ModuleInfo[]> Modules(HttpClient client)
        => (await client.GetFromJsonAsync<ModuleInfo[]>("/api/modules", Ct))!;
}
