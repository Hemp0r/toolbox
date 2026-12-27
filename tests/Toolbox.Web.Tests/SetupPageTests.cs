using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class SetupPageTests : WebTest
{
    private static readonly KnownUser Anna = new(Guid.Parse("0190a000-0000-7000-8000-00000000a001"), "anna", false);

    public SetupPageTests()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("setup");
        Api.User = Api.User with { Setup = true };
        Api.Overview = Api.Overview with
        {
            Modules =
            [
                new("snippets", true, null, new(true, true, [], [])),
                new("bilder", true, null, new(false, false, [Anna.Id], [])),
            ],
            Users = [Anna],
            Groups = ["familie"],
        };
    }

    private IRenderedComponent<Setup> OpenPage()
    {
        var page = Render<Setup>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    private static IElement Choice(IRenderedComponent<Setup> page, int row, string label)
        => page.FindAll(".zeile")[row].QuerySelectorAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!;

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Theory]
    [InlineData(false, "Du wirst Admin (anna).")]
    [InlineData(true, "Du bist Admin (anna).")]
    public void Says_what_completing_means(bool admin, string expected)
    {
        Api.User = Api.User with { Admin = admin };

        var page = OpenPage();

        Assert.Equal("Richte die Toolbox ein", page.Find("h1").TextContent);
        Assert.Contains(expected, page.Find(".einleitung").TextContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Says_what_the_server_can_protect(bool files)
    {
        Api.Overview = Api.Overview with { Protection = new(files, false, true) };

        var page = OpenPage();

        Assert.Contains($"Schutz: Dateien {(files ? "ja" : "nein")} · Netz nein · Signale ja", page.Markup);
        Assert.Equal(!files, page.Markup.Contains("Dieser Server kann Module nicht abschotten."));
    }

    [Fact]
    public void Existing_rules_are_preselected()
    {
        var page = OpenPage();

        Assert.Equal((true, true), (Choice(page, 0, "An").IsChecked(), Choice(page, 0, "Alle").IsChecked()));
        Assert.Equal((false, true), (Choice(page, 1, "An").IsChecked(), Choice(page, 1, "Auswählen").IsChecked()));
        Assert.True(Choice(page, 1, "anna").IsChecked());
    }

    [Fact]
    public void Completing_sends_all_modules_once()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.StartsWith("POST", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = OpenPage();
        Choice(page, 1, "An").Change(true);

        var button = Button(page, "Einrichtung abschließen");
        button.Click();
        button.Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
        answer.SetResult();

        page.WaitForAssertion(() => Assert.Equal("http://localhost/", Address));
        Assert.Equal(
            [
                "POST /api/modules/setup {\"modules\":{"
                    + "\"snippets\":{\"enabled\":true,\"everyone\":true,\"users\":[],\"groups\":[]},"
                    + $"\"bilder\":{{\"enabled\":true,\"everyone\":false,\"users\":[\"{Anna.Id}\"],\"groups\":[]}}}}}}",
            ],
            Writes);
        Assert.True(Services.GetRequiredService<Rights>().Me!.Admin);
    }

    [Theory]
    [InlineData("1.0.0", "http://localhost/module")]
    [InlineData(null, "http://localhost/")]
    public void Afterwards_the_admin_sees_what_else_there_is(string? version, string address)
    {
        Api.Overview = Api.Overview with
        {
            Catalog = new(false, [], [new("wetter", "Wetter", "Wetter", null, version, 1, null, version is null ? "Läuft hier nicht" : null)], null, null),
        };
        var page = OpenPage();
        Button(page, "Einrichtung abschließen").Click();
        page.WaitForAssertion(() => Assert.Equal(address, Address));
    }

    [Fact]
    public void Selecting_nobody_asks_first()
    {
        var page = OpenPage();
        Choice(page, 0, "Auswählen").Change("on");

        Button(page, "Einrichtung abschließen").Click();
        Assert.Empty(Writes);
        Assert.Contains("Dann kann niemand Snippets benutzen.", page.Markup);

        Button(page, "Einrichtung abschließen").Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
    }

    [Fact]
    public async Task Later_goes_to_the_start_page_and_is_remembered()
    {
        var page = OpenPage();

        Button(page, "Später").Click();

        page.WaitForAssertion(() => Assert.Equal("http://localhost/", Address));
        Assert.Empty(Writes);
        Assert.Contains(JSInterop.Invocations["sessionStorage.setItem"], i => Equals(i.Arguments[0], SetupKey));
        Assert.True(await Services.GetRequiredService<Session>().IsSetupPostponedAsync());
    }

    [Fact]
    public void Too_late_explains_itself()
    {
        Api.WriteError = (HttpStatusCode.Forbidden, "");
        var page = OpenPage();

        Button(page, "Einrichtung abschließen").Click();

        page.WaitForAssertion(() => AssertClosed(page));
    }

    /// <summary>Jemand war schneller: Von hier muss es zur Startseite gehen und nicht im Kreis.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_setup_lets_go_of_the_start_page(bool reopened)
    {
        var layout = Render<MainLayout>(parameters => parameters.Add(l => l.Body, builder =>
        {
            builder.OpenComponent<Setup>(0);
            builder.CloseComponent();
        }));
        layout.WaitForAssertion(() => Assert.True(Services.GetRequiredService<Rights>().Loaded && HasButton(layout, "Später")));
        Api.User = Api.User with { Setup = false };
        Api.WriteError = (HttpStatusCode.Forbidden, "");
        if (reopened)
            Render<Setup>();
        else
            Button(layout, "Einrichtung abschließen").Click();
        layout.WaitForAssertion(() => Assert.False(Services.GetRequiredService<Rights>().Me!.Setup));

        Services.GetRequiredService<NavigationManager>().NavigateTo("");

        Assert.Equal("http://localhost/", Address);
    }

    [Fact]
    public void Without_the_right_there_is_nothing_to_do()
    {
        Api.User = Api.User with { Setup = false };

        AssertClosed(OpenPage());
    }

    private static void AssertClosed(IRenderedComponent<Setup> page)
    {
        Assert.Contains("Die Einrichtung ist schon abgeschlossen", page.Find(".hinweis").TextContent);
        Assert.Equal("", page.Find("a").GetAttribute("href"));
        Assert.Empty(page.FindAll(".zeile, button"));
    }

    [Fact]
    public void Other_errors_keep_the_input()
    {
        Api.WriteError = (HttpStatusCode.ServiceUnavailable, "Gerade nicht.");
        var page = OpenPage();
        Choice(page, 1, "An").Change(true);

        Button(page, "Einrichtung abschließen").Click();

        page.WaitForAssertion(() => Assert.Equal("Gerade nicht.", page.Find("[role=alert]").TextContent));
        Assert.True(Choice(page, 1, "An").IsChecked());
        Assert.False(Button(page, "Einrichtung abschließen").HasAttribute("disabled"));
    }
}
