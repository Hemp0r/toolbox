using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Cli;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

public sealed class UserCommandTests : IDisposable
{
    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
    public async Task Ambiguous_user_name_changes_nothing()
    {
        var client = await _factory.CreateSessionClient("anna");
        await client.GetAsync("/test/login?name=anna&sub=zweite", Ct);

        var (exitCode, _, error) = await Run("disable", "anna");

        Assert.Equal(1, exitCode);
        Assert.Contains("Mehrere", error);
        await WithDatabase(async db => Assert.False(await db.Users.AnyAsync(u => u.Disabled, Ct)));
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
        Assert.Contains("toolbox user", error);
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
