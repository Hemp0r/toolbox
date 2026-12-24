using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

/// <summary>Tokens für KI-Agenten gelten nur am MCP-Port, alle anderen nur an der normalen API.</summary>
public sealed class AgentTokenTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good", "snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("agentRead")]
    [InlineData("agentWrite")]
    public async Task Agent_token_is_refused_by_the_api(string access)
    {
        var client = await ClientWith($$"""{"name":"x","modules":["snippets"],"access":"{{access}}"}""");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/snippets", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Save(client)).StatusCode);

        // Zählt wie jedes ungültige Token: nach zehn Versuchen ist Schluss.
        for (var i = 3; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Access_defaults_to_api()
    {
        var client = await ClientWith("""{"name":"x","modules":["snippets"]}""");

        Assert.Equal(HttpStatusCode.Created, (await Save(client)).StatusCode);
        Assert.Equal(["api"], await ListedAccess());
    }

    [Theory]
    [InlineData("\"admin\"")]
    [InlineData("7")]
    [InlineData("1")]
    public async Task Unknown_access_returns_400(string access)
    {
        var session = await _factory.CreateSessionClient("anna");

        var response = await Post(session, $$"""{"name":"x","modules":["snippets"],"access":{{access}}}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ListedAccess());
    }

    [Fact]
    public async Task Tokens_from_before_the_migration_stay_api_tokens()
    {
        using var toolbox = new TestToolbox();
        var provider = toolbox.Start();
        Directory.CreateDirectory(toolbox.DataDirectory);
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var initial = db.Database.GetMigrations().First();
        await db.GetService<IMigrator>().MigrateAsync(initial, Ct);
        var (user, token) = (Guid.NewGuid(), Guid.NewGuid());
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO core_users (Id, Issuer, Subject, Name, Disabled, SessionStamp, CreatedAt)
            VALUES ({user}, 'i', 's', 'anna', 0, {Guid.NewGuid()}, '2026-12-01 00:00:00')
            """, Ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO core_tokens (Id, UserId, Name, Hash, Modules, CreatedAt, ExpiresAt)
            VALUES ({token}, {user}, 'alt', {Convert.ToHexString(SHA256.HashData("tbx_alt"u8))}, '["snippets"]', '2026-12-01 00:00:00', '2027-12-01 00:00:00')
            """, Ct);

        await TestToolbox.Migrate(provider);

        Assert.Equal(TokenAccess.Api, (await db.Tokens.SingleAsync(Ct)).Access);
        var tokens = new TokenService(db, toolbox.Clock);
        Assert.NotNull(await tokens.AuthenticateAsync("tbx_alt", agent: false, Ct));
        Assert.Null(await tokens.AuthenticateAsync("tbx_alt", agent: true, Ct));
    }

    [Theory]
    [InlineData(TokenAccess.AgentRead, false)]
    [InlineData(TokenAccess.AgentWrite, true)]
    public async Task Agent_token_carries_its_right(TokenAccess access, bool write)
    {
        var created = await Create($$"""{"name":"x","modules":["snippets"],"access":"{{JsonNamingPolicy.CamelCase.ConvertName(access.ToString())}}"}""");
        using var scope = _factory.Services.CreateScope();

        var principal = await scope.ServiceProvider.GetRequiredService<TokenService>()
            .AuthenticateAsync(created.Token, agent: true, Ct);

        Assert.True(principal!.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Agent));
        Assert.Equal(write, principal.HasClaim(claim => claim.Type == ToolboxClaims.Write));
    }

    private static Task<HttpResponseMessage> Save(HttpClient client)
        => client.PostAsync("/api/snippets", new StringContent("Hallo", Encoding.UTF8, "text/plain"), Ct);

    private static Task<HttpResponseMessage> Post(HttpClient session, string body)
        => session.PostAsync("/api/tokens", new StringContent(body, Encoding.UTF8, "application/json"), Ct);

    private async Task<CreatedToken> Create(string body)
    {
        var response = await Post(await _factory.CreateSessionClient("anna"), body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;
    }

    private async Task<HttpClient> ClientWith(string body)
    {
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Create(body)).Token);
        return client;
    }

    private async Task<string?[]> ListedAccess()
    {
        var session = await _factory.CreateSessionClient("anna");
        var tokens = await session.GetFromJsonAsync<JsonElement>("/api/tokens", Ct);
        return [.. tokens.EnumerateArray().Select(t => t.GetProperty("access").GetString())];
    }
}
