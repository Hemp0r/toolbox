using System.Net;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class StartPageTests : WebTest
{
    private BunitNavigationManager Browser => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    // Die Rechte lädt der Rahmen.
    private IRenderedComponent<MainLayout> Open()
        => Render<MainLayout>(parameters => parameters.Add(l => l.Body, builder =>
        {
            builder.OpenComponent<Start>(0);
            builder.CloseComponent();
        }));

    private void LeadsTo(string path)
    {
        var layout = Open();

        layout.WaitForAssertion(() => Assert.Equal($"http://localhost/{path}", Address));
        // Sonst führte "Zurück" im Browser immer wieder hierher.
        Assert.True(Browser.History.First().Options.ReplaceHistoryEntry);
    }

    private void NoAreas() => Services.AddSingleton(new Navigation([typeof(Tokens)]));

    [Fact]
    public void Start_page_opens_the_first_entry()
    {
        Api.Module = new("wetter", true, HasPage: true);
        Api.OtherModules.Add(new("bilder", true));

        LeadsTo("bilder");
    }

    [Fact]
    public void Snippets_comes_first()
    {
        Api.OtherModules.AddRange([new("dateien", true), new("a1", true, Name: "Äpfel", HasPage: true)]);

        LeadsTo("m/snippets");
        Assert.Equal(
            ["m/snippets", "dateien", "generatoren", "m/a1"],
            Services.GetRequiredService<Rights>().Entries(Services.GetRequiredService<Navigation>()).Select(e => e.Address));
    }

    [Fact]
    public void Switched_off_snippets_opens_the_next_entry()
    {
        Api.Module = new("dateien", true);

        LeadsTo("dateien");
    }

    [Fact]
    public void Only_a_module_with_a_page_is_opened()
    {
        NoAreas();
        Api.Module = new("a1", true);
        Api.OtherModules.Add(new("b2", true, HasPage: true));

        LeadsTo("m/b2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Without_entries_the_start_page_says_so(bool admin)
    {
        NoAreas();
        Api.Module = new("a1", true);
        Api.User = Api.User with { Admin = admin };

        var layout = Open();

        layout.WaitForAssertion(() => Assert.Equal("Noch kein Modul da", layout.Find("main h1").TextContent));
        Assert.Equal(admin ? ["module"] : [], layout.FindAll("main a").Select(a => a.GetAttribute("href")));
        Assert.Equal(!admin, layout.Find("main").TextContent.Contains("Frag einen Admin"));
        Assert.Equal("http://localhost/", Address);
    }

    [Fact]
    public async Task Module_installed_meanwhile_is_opened()
    {
        NoAreas();
        Api.Module = new("a1", true);
        var layout = Open();
        layout.WaitForAssertion(() => Assert.Equal("Noch kein Modul da", layout.Find("main h1").TextContent));

        Api.OtherModules.Add(new("b2", true, HasPage: true));
        await layout.InvokeAsync(Services.GetRequiredService<Rights>().LoadAsync);

        layout.WaitForAssertion(() => Assert.Equal("http://localhost/m/b2", Address));
    }

    [Fact]
    public void Failed_loading_can_be_repeated()
    {
        Api.Fails = (HttpStatusCode.ServiceUnavailable, "Die Toolbox startet gerade.");
        var layout = Open();
        layout.WaitForAssertion(() => Assert.Equal(
            "Die Toolbox startet gerade.", layout.Find("main [role=alert]").TextContent));
        Assert.Equal("http://localhost/", Address);

        Button(layout, "Noch einmal versuchen").Click();
        layout.WaitForAssertion(() => Assert.Equal(2, Api.Requests.Count(r => r == "GET /api/me")));
        layout.WaitForAssertion(() => Assert.True(HasButton(layout, "Noch einmal versuchen")));

        Api.Fails = null;
        Button(layout, "Noch einmal versuchen").Click();

        layout.WaitForAssertion(() => Assert.Equal("http://localhost/m/snippets", Address));
    }

    [Fact]
    public void Ended_session_leads_to_the_login()
    {
        Api.SessionEnded = true;

        var layout = Open();

        layout.WaitForAssertion(() => Assert.Equal("http://localhost/login?returnUrl=%2F", Address));
    }

    [Fact]
    public void Setup_still_comes_first()
    {
        Api.User = Api.User with { Setup = true };

        LeadsTo("setup");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Postponed_setup_is_not_opened_again(bool reloaded)
    {
        Api.User = Api.User with { Setup = true };
        if (reloaded)
            JSInterop.Setup<string?>("sessionStorage.getItem", SetupKey).SetResult("1");
        else
            await Services.GetRequiredService<Session>().PostponeSetupAsync();

        LeadsTo("m/snippets");
    }
}
