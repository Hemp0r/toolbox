using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Auth;
using Toolbox.Host.Cli;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

public sealed class UserCommandTests : IDisposable
{
    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Me(Guid Id);

    [Fact]
    public async Task Disable_blocks_session_and_deletes_tokens()
    {
        var anna = await _factory.CreateSessionClient("anna");
        var annasToken = await _factory.CreateTokenClient("anna", "good");
        var bert = await _factory.CreateSessionClient("bert");
        var bertsToken = await _factory.CreateTokenClient("bert", "good");

        var (exitCode, _, _) = await Run("disable", "anna");

        Assert.Equal(0, exitCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anna.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await annasToken.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bertsToken.GetAsync("/api/me", Ct)).StatusCode);
        await WithDatabase(async db => Assert.Equal(1, await db.Tokens.CountAsync(Ct)));
        var (_, list, _) = await Run("list");
        Assert.Matches(@"anna\s+gesperrt", list);
        Assert.Matches(@"bert\s+aktiv", list);
    }

    [Fact]
    public async Task Disable_locks_out_agents_at_once()
    {
        var annasAgent = await _factory.CreateAgentClient("anna", "good", write: true);
        var bertsAgent = await _factory.CreateAgentClient("bert", "good", write: true);

        await Run("disable", "anna");

        Assert.Equal(HttpStatusCode.Unauthorized, (await annasAgent.PostAsync("/api/good/mcp", null, Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, (await bertsAgent.PostAsync("/api/good/mcp", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Enable_allows_new_login_but_not_old_cookie()
    {
        var old = await _factory.CreateSessionClient("anna");
        await Run("disable", "anna");
        // Ein Token, das während des Sperrens noch entstanden ist, darf nicht wieder aufleben.
        await WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(Ct);
            db.Tokens.Add(new ApiToken { UserId = user.Id, Name = "rest", Hash = "00" });
            await db.SaveChangesAsync(Ct);
        });

        var (exitCode, _, _) = await Run("enable", "anna");

        Assert.Equal(0, exitCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/me", Ct)).StatusCode);
        var fresh = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/me", Ct)).StatusCode);
        await WithDatabase(async db => Assert.False(await db.Tokens.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Enable_of_active_user_keeps_session_and_tokens()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");

        var (exitCode, _, _) = await Run("enable", "anna");

        Assert.Equal(0, exitCode);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await token.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("enable")]
    public async Task Unknown_user_name_returns_exit_code_1(string command)
    {
        await _factory.CreateSessionClient("anna");

        var (exitCode, _, error) = await Run(command, "niemand");

        Assert.Equal(1, exitCode);
        Assert.Contains("niemand", error);
    }

    [Fact]
    public async Task Disable_by_id_locks_only_one_of_two_users_with_the_same_name()
    {
        var (first, firstToken, firstId) = await SignIn("sub-eins", "anna");
        var (second, secondToken, secondId) = await SignIn("sub-zwei", "anna");

        var (exitCode, _, _) = await Run("disable", secondId.ToString());

        Assert.Equal(0, exitCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondToken.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await firstToken.GetAsync("/api/me", Ct)).StatusCode);
        await WithDatabase(async db => Assert.Equal(firstId, (await db.Tokens.SingleAsync(Ct)).UserId));

        Assert.Equal(0, (await Run("enable", secondId.ToString())).ExitCode);
        await WithDatabase(async db => Assert.False(await db.Users.AnyAsync(u => u.Disabled, Ct)));
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("enable")]
    public async Task Ambiguous_user_name_changes_nothing_and_lists_the_ids(string command)
    {
        var (_, _, firstId) = await SignIn("sub-eins", "anna");
        var (_, _, secondId) = await SignIn("sub-zwei", "anna");
        var before = await Snapshot();

        var (exitCode, _, error) = await Run(command, "anna");

        Assert.Equal(1, exitCode);
        Assert.Contains("ID", error);
        var created = _factory.Clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd");
        foreach (var id in new[] { firstId, secondId })
            Assert.Matches($"{created}.*{id}", error);
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task Name_equal_to_another_users_id_changes_nothing()
    {
        var (_, _, annaId) = await SignIn("sub-eins", "anna");
        var (_, _, otherId) = await SignIn("sub-zwei", annaId.ToString());
        var before = await Snapshot();

        var (exitCode, _, error) = await Run("disable", annaId.ToString());

        Assert.Equal(1, exitCode);
        Assert.Contains(annaId.ToString(), error);
        Assert.Contains(otherId.ToString(), error);
        // Hier hilft "die ID verwenden" nicht für beide.
        Assert.Contains("über seinen Namen", error);
        Assert.Equal(before, await Snapshot());
        // Beide bleiben trotzdem sperrbar.
        Assert.Equal(0, (await Run("disable", "anna")).ExitCode);
        Assert.Equal(0, (await Run("disable", otherId.ToString())).ExitCode);
        await WithDatabase(async db => Assert.Equal(2, await db.Users.CountAsync(u => u.Disabled, Ct)));
    }

    [Fact]
    public async Task List_shows_id_name_creation_date_and_state()
    {
        var (_, _, id) = await SignIn("sub-eins", "anna");

        var (_, output, _) = await Run("list");

        var created = _factory.Clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd");
        Assert.Matches($"^anna  aktiv  seit {created}  {id}\\s*$", output);
    }

    [Theory]
    [InlineData]
    [InlineData("disable")]
    [InlineData("loeschen", "anna")]
    [InlineData("list", "anna")]
    public async Task Wrong_arguments_print_usage(params string[] args)
    {
        var (exitCode, _, error) = await Run(args);

        Assert.Equal(1, exitCode);
        Assert.Contains("toolbox user list | disable <name|id> | enable <name|id>", error);
    }

    [Fact]
    public async Task Missing_database_returns_exit_code_1_and_creates_nothing()
    {
        var (exitCode, _, error) = await Run("list");

        Assert.Equal(1, exitCode);
        Assert.Contains(Path.Combine(_factory.DataDirectory, "toolbox.db"), error);
        Assert.False(Directory.Exists(_factory.DataDirectory));
    }

    [Fact]
    public async Task Program_runs_user_command_without_auth_settings_while_service_is_running()
    {
        await _factory.CreateSessionClient("anna");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "Toolbox.Host.dll"), "user", "disable", "anna" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["Data__Directory"] = _factory.DataDirectory;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        Assert.Equal("", await error);
        Assert.Contains("gesperrt", await output);
        Assert.Equal(0, process.ExitCode);
        await WithDatabase(async db => Assert.True((await db.Users.SingleAsync(Ct)).Disabled));
    }

    /// <summary>Ein Nutzer mit frei wählbarem Subject, samt Sitzung und Token.</summary>
    private async Task<(HttpClient Session, HttpClient Token, Guid Id)> SignIn(string subject, string name)
    {
        var session = _factory.CreateAnonymousClient();
        (await session.GetAsync($"/test/login?sub={subject}&name={name}", Ct)).EnsureSuccessStatusCode();
        var response = await session.PostAsJsonAsync("/api/tokens", new CreateTokenRequest("test", ["good"], null), Ct);
        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;

        var token = _factory.CreateAnonymousClient();
        token.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Token);
        return (session, token, (await session.GetFromJsonAsync<Me>("/api/me", Ct))!.Id);
    }

    private async Task<string> Snapshot()
    {
        var snapshot = "";
        await WithDatabase(async db =>
        {
            var users = await db.Users.OrderBy(u => u.Id).ToListAsync(Ct);
            var tokens = await db.Tokens.OrderBy(t => t.Id).Select(t => t.Id).ToListAsync(Ct);
            snapshot = string.Join(';', users.Select(u => $"{u.Id} {u.Disabled} {u.SessionStamp}"))
                + "|" + string.Join(';', tokens);
        });
        return snapshot;
    }

    private async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Data:Directory"] = _factory.DataDirectory })
            .Build();
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await UserCommand.RunAsync(args, config, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private async Task WithDatabase(Func<CoreDbContext, Task> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }
}
