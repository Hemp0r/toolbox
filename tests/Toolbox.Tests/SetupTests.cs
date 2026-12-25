using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Toolbox.Client;

namespace Toolbox.Tests;

/// <summary>Wer die Einrichtung sieht und was das Abschließen bewirkt.</summary>
public sealed class SetupTests : IDisposable
{
    private const string Url = "/api/modules/setup";

    private static readonly object Nothing = new { modules = new { } };

    private readonly ToolboxFactory _factory = new(["good", "other"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Oldest_account_sees_the_setup_whoever_comes_first()
    {
        await Create("anna", "bert");

        var bert = await _factory.CreateSessionClient("bert");
        Assert.Equal((false, false), await AdminAndSetup(bert));
        Assert.Equal(HttpStatusCode.Forbidden, (await bert.GetAsync("/api/modules/admin", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(bert));

        var anna = await _factory.CreateSessionClient("anna");
        Assert.Equal((false, true), await AdminAndSetup(anna));
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/api/modules/admin", Ct)).StatusCode);
        // Verwalten darf erst, wer abgeschlossen hat.
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.PutAsJsonAsync(
            "/api/modules/good/access", new ModuleRules(true, true, [], []), Ct)).StatusCode);
    }

    [Fact]
    public async Task Disabled_oldest_account_makes_room_for_the_next()
    {
        await Create("anna", "bert");
        await Change("anna", user => user.Disabled = true);

        Assert.Equal((false, true), await AdminAndSetup(await _factory.CreateSessionClient("bert")));
    }

    [Fact]
    public async Task Existing_admin_sees_it_instead_of_the_oldest()
    {
        await Create("anna", "bert");
        await Change("bert", user => user.IsAdmin = true);

        Assert.Equal((false, false), await AdminAndSetup(await _factory.CreateSessionClient("anna")));
        Assert.Equal((true, true), await AdminAndSetup(await _factory.CreateSessionClient("bert")));

        // Ein gesperrter Admin blockiert die Einrichtung nicht.
        await Change("bert", user => user.Disabled = true);
        Assert.Equal((false, true), await AdminAndSetup(await _factory.CreateSessionClient("anna")));
    }

    [Fact]
    public async Task Admin_group_sees_it_instead_of_the_oldest()
    {
        UseAdminGroup();
        await Create("anna");

        var anna = await _factory.CreateSessionClient("anna", "familie");
        var bert = await _factory.CreateSessionClient("bert", "chefs");

        Assert.Equal((false, false), await AdminAndSetup(anna));
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(anna));
        Assert.Equal((true, true), await AdminAndSetup(bert));
    }

    [Fact]
    public async Task Completing_makes_admin_and_saves_the_choice()
    {
        await Create("anna", "bert");
        var anna = await _factory.CreateSessionClient("anna");
        var bert = await _factory.CreateSessionClient("bert");
        var annaId = await _factory.UserId("anna");

        await new ToolboxClient(anna).CompleteSetupAsync(
            new Dictionary<string, ModuleRules> { ["good"] = new(true, false, [annaId], []) }, Ct);

        Assert.Equal((true, false), await AdminAndSetup(anna));
        Assert.Equal((false, false), await AdminAndSetup(bert));
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/api/good/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bert.GetAsync("/api/good/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync("/api/other/ping", Ct)).StatusCode);
        await _factory.WithDatabase(async db =>
        {
            var setup = await db.Setup.SingleAsync(Ct);
            Assert.Equal((annaId, _factory.Clock.GetUtcNow().UtcDateTime), (setup.CompletedBy, setup.CompletedAt));
        });
        Assert.Contains(_factory.LogMessages, m => m.Contains("Einrichtung") && m.Contains($"{annaId}"));
        Assert.Contains(_factory.LogMessages, m => m.Contains("Modul good") && m.Contains($"{annaId}"));
    }

    /// <summary>Sonst überlebte das Recht den Austritt aus der Gruppe.</summary>
    [Fact]
    public async Task Completing_through_the_group_appoints_nobody()
    {
        UseAdminGroup();
        var anna = await _factory.CreateSessionClient("anna", "chefs");

        Assert.Equal(HttpStatusCode.NoContent, await Complete(anna));

        Assert.Equal((true, false), await AdminAndSetup(anna));
        Assert.Equal((false, false), await AdminAndSetup(await _factory.CreateSessionClient("anna", "familie")));
    }

    [Fact]
    public async Task Second_completion_is_refused()
    {
        var anna = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.NoContent, await Complete(anna));

        Assert.Equal(HttpStatusCode.Forbidden, await Complete(anna));
    }

    [Fact]
    public async Task Setup_stays_closed_without_admins()
    {
        var anna = await _factory.CreateSessionClient("anna");
        await Complete(anna);
        await Change("anna", user => user.IsAdmin = false);

        Assert.Equal((false, false), await AdminAndSetup(anna));
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(anna));
    }

    [Fact]
    public async Task Simultaneous_completions_yield_one()
    {
        var anna = await _factory.CreateSessionClient("anna");

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Complete(anna)));

        Assert.Single(answers, HttpStatusCode.NoContent);
        Assert.Equal(19, answers.Count(a => a == HttpStatusCode.Forbidden));
    }

    public static TheoryData<object> BadChoices =>
    [
        new { },
        new { modules = new { gibtsnicht = new ModuleRules(true, true, [], []) } },
        new { modules = new { good = (object?)null } },
        new { modules = new { other = new ModuleRules(false, true, [], []), good = new ModuleRules(true, false, [Guid.NewGuid()], []) } },
    ];

    [Theory]
    [MemberData(nameof(BadChoices), DisableDiscoveryEnumeration = true)]
    public async Task Bad_choice_changes_nothing(object choice)
    {
        var anna = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.BadRequest, (await anna.PostAsJsonAsync(Url, choice, Ct)).StatusCode);

        Assert.Equal((false, true), await AdminAndSetup(anna));
        await _factory.WithDatabase(async db => Assert.False(await db.Modules.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Token_of_the_oldest_account_cannot_complete()
    {
        var token = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal((false, false), await AdminAndSetup(token));
        Assert.Equal(HttpStatusCode.Forbidden, await Complete(token));
        Assert.Equal(HttpStatusCode.Unauthorized, await Complete(_factory.CreateAnonymousClient()));
    }

    private void UseAdminGroup()
    {
        _factory.Settings["Auth:Groups"] = "true";
        _factory.Settings["Auth:AdminGroup"] = "chefs";
    }

    /// <summary>Legt die Konten in dieser Reihenfolge an.</summary>
    private async Task Create(params string[] names)
    {
        foreach (var name in names)
        {
            await _factory.CreateSessionClient(name);
            _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    private Task Change(string name, Action<Toolbox.Host.Data.User> change) => _factory.WithDatabase(async db =>
    {
        change(await db.Users.SingleAsync(u => u.Name == name, Ct));
        await db.SaveChangesAsync(Ct);
    });

    private static async Task<HttpStatusCode> Complete(HttpClient client)
        => (await client.PostAsJsonAsync(Url, Nothing, Ct)).StatusCode;

    private static async Task<(bool Admin, bool Setup)> AdminAndSetup(HttpClient client)
    {
        var me = await new ToolboxClient(client).GetMeAsync(Ct);
        return (me.Admin, me.Setup);
    }
}
