using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Auth;
using Toolbox.Host.Cli;

namespace Toolbox.Tests;

/// <summary>Wer Admin ist, und woher die Gruppen kommen.</summary>
public sealed class AdminTests : IDisposable
{
    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nobody_is_admin_after_login()
    {
        await _factory.CreateSessionClient("anna");

        Assert.False(await IsAdmin("anna"));
    }

    [Fact]
    public async Task Command_makes_admin_and_takes_it_back()
    {
        var anna = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        await _factory.CreateSessionClient("bert");

        Assert.Equal(0, (await Run("admin", "anna")).ExitCode);
        Assert.True(await IsAdmin("anna"));
        Assert.False(await IsAdmin("bert"));
        var list = (await Run("list")).Output;
        Assert.Matches(@"(?m)^anna .*admin", list);
        Assert.DoesNotMatch(@"(?m)^bert .*admin", list);

        var (exitCode, output, _) = await Run("unadmin", "anna");
        Assert.Equal(0, exitCode);
        // Sonst hielte man jemanden für entmachtet, der es über Authelia noch ist.
        Assert.Contains("group", output);
        Assert.False(await IsAdmin("anna"));
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await token.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Unknown_and_ambiguous_names_change_nothing()
    {
        await _factory.CreateSessionClient("anna");
        await _factory.CreateClient().GetAsync("/test/login?name=anna&sub=zweite", Ct);

        Assert.Equal(1, (await Run("admin", "carl")).ExitCode);
        var (exitCode, _, error) = await Run("admin", "anna");

        Assert.Equal(1, exitCode);
        Assert.Contains("several users", error);
        await _factory.WithDatabase(async db => Assert.False(await db.Users.AnyAsync(u => u.IsAdmin, Ct)));
    }

    [Fact]
    public async Task Disabled_admin_is_no_admin()
    {
        await _factory.CreateSessionClient("anna");
        await Run("admin", "anna");

        await Run("disable", "anna");

        Assert.False(await IsAdmin("anna"));
    }

    [Fact]
    public async Task Member_of_the_admin_group_is_admin_until_the_next_login_without_it()
    {
        UseGroups("toolbox-admins");
        await _factory.CreateSessionClient("anna", "familie", "toolbox-admins");
        await _factory.CreateSessionClient("bert", "familie");

        Assert.True(await IsAdmin("anna"));
        Assert.False(await IsAdmin("bert"));

        await _factory.CreateSessionClient("anna", "familie");
        Assert.False(await IsAdmin("anna"));
    }

    [Fact]
    public async Task Groups_are_ignored_when_switched_off()
    {
        await _factory.CreateSessionClient("anna");
        // So steht es da, wenn die Gruppen vorher eingeschaltet waren.
        await _factory.WithDatabase(db => db.Users.ExecuteUpdateAsync(
            user => user.SetProperty(u => u.Groups, new[] { "toolbox-admins" }), Ct));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Toolbox.Host.Data.CoreDbContext>();

        Assert.False(await new Admins(db, new GroupSettings(false, "toolbox-admins")).IsAdminAsync(await _factory.UserId("anna"), Ct));
        Assert.True(await new Admins(db, new GroupSettings(true, "toolbox-admins")).IsAdminAsync(await _factory.UserId("anna"), Ct));
    }

    [Theory]
    [InlineData(null, "toolbox-admins", "Auth:AdminGroup")]
    [InlineData("false", "toolbox-admins", "Auth:AdminGroup")]
    [InlineData("ja", null, "true")]
    public void Contradicting_settings_prevent_the_start(string? groups, string? adminGroup, string expected)
    {
        if (groups is not null)
            _factory.Settings["Auth:Groups"] = groups;
        if (adminGroup is not null)
            _factory.Settings["Auth:AdminGroup"] = adminGroup;

        var error = Assert.Throws<InvalidOperationException>(() => _factory.CreateAnonymousClient());

        Assert.Contains("Auth:Groups", error.Message);
        Assert.Contains(expected, error.Message);
    }

    public static TheoryData<object?, string[]> Answers => new()
    {
        { new[] { "a", "b", "a" }, ["a", "b"] },
        { "a", ["a"] },
        { null, [] },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task Groups_from_authelia(object? answer, string[] expected)
    {
        UseGroups(null);
        _factory.Authelia.Groups = new[] { "alt" };
        await Login();
        _factory.Authelia.Groups = answer;

        await Login();

        await _factory.WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(Ct);
            Assert.Equal(expected, user.Groups);
            Assert.Equal(_factory.Clock.GetUtcNow().UtcDateTime, user.GroupsReadAt);
        });
    }

    [Fact]
    public async Task Without_the_setting_no_groups_are_stored()
    {
        _factory.Authelia.Groups = new[] { "a" };

        await Login();

        await _factory.WithDatabase(async db => Assert.Empty((await db.Users.SingleAsync(Ct)).Groups));
    }

    [Theory]
    [InlineData(false, "openid profile")]
    [InlineData(true, "openid profile groups")]
    public async Task Scope_groups_is_only_requested_when_switched_on(bool on, string scope)
    {
        if (on)
            UseGroups(null);

        Assert.Equal(scope, (await Login())["scope"]);
    }

    /// <summary>Hunderte Gruppen im Cookie sprengten sonst die Kopfzeilen.</summary>
    [Fact]
    public async Task Groups_do_not_grow_the_cookie()
    {
        UseGroups(null);
        _factory.Authelia.Groups = Enumerable.Range(0, 300).Select(i => $"eine-ziemlich-lange-gruppe-{i}").ToArray();
        var client = _factory.CreateAnonymousClient();

        var (callback, _) = await _factory.LoginThroughAuthelia(client, "/");

        Assert.All(callback.Headers.GetValues("Set-Cookie"), cookie => Assert.InRange(cookie.Length, 1, 2000));
    }

    private void UseGroups(string? adminGroup)
    {
        _factory.Settings["Auth:Groups"] = "true";
        if (adminGroup is not null)
            _factory.Settings["Auth:AdminGroup"] = adminGroup;
    }

    private async Task<Dictionary<string, string>> Login()
    {
        var (callback, query) = await _factory.LoginThroughAuthelia(_factory.CreateAnonymousClient(), "/");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return query;
    }

    private async Task<bool> IsAdmin(string name)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Admins>().IsAdminAsync(await _factory.UserId(name), Ct);
    }

    /// <summary>Wer sich den Zugang zurückholen will, soll nicht glauben, das reiche schon.</summary>
    [Fact]
    public async Task Appointing_a_disabled_user_says_what_is_missing()
    {
        await _factory.CreateSessionClient("anna");
        await Run("disable", "anna");

        var (exitCode, output, _) = await Run("admin", "anna");

        Assert.Equal(0, exitCode);
        Assert.Equal("\"anna\" is an admin, but blocked. This only takes effect after \"toolbox user enable\".", output.Trim());
    }

    private async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Data:Directory"] = _factory.DataDirectory })
            .Build();
        var (output, error) = (new StringWriter(), new StringWriter());
        return (await UserCommand.RunAsync(args, config, output, error), output.ToString(), error.ToString());
    }
}
