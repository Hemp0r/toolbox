using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class ModulesPageTests : WebTest
{
    private static readonly KnownUser Anna = new(Guid.Parse("0190a000-0000-7000-8000-00000000a001"), "anna", false);
    private static readonly KnownUser Bert = new(Guid.Parse("0190a000-0000-7000-8000-00000000b002"), "bert", false);

    private static readonly ModuleRules Open = new(true, true, [], []);

    public ModulesPageTests()
    {
        Api.User = Api.User with { Admin = true };
        Api.Overview = new(
            [
                new("snippets", true, null, Open),
                new("bilder", true, null, new(true, false, [Anna.Id], ["familie"])),
            ],
            [Anna, Bert], ["familie", "freunde"], true);
    }

    private IRenderedComponent<Modules> OpenPage()
    {
        var page = Render<Modules>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    // Jedes Mal neu suchen: nach dem Zeichnen gelten alte Elemente nicht mehr.
    private static IElement Row(IRenderedComponent<Modules> page, string title)
        => page.FindAll(".zeile").Single(r => r.QuerySelector("strong")!.TextContent == title);

    private static IElement Choice(IElement row, string label)
        => row.QuerySelectorAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!;

    private static bool Has(IElement row, string label)
        => row.QuerySelectorAll("label").Any(l => l.TextContent.Trim() == label);

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Says_when_groups_take_effect(bool groupsEnabled)
    {
        Api.Overview = Api.Overview with { GroupsEnabled = groupsEnabled };

        var page = OpenPage();

        Assert.Equal(groupsEnabled, Row(page, "Bilder").TextContent.Contains("Gruppen gelten erst ab der nächsten Anmeldung"));
    }

    [Fact]
    public void Says_that_a_module_is_being_set_up()
    {
        const string note = "Wird eingerichtet";
        Api.Overview = Api.Overview with
        {
            Modules =
            [
                new("snippets", true, null, Open, Pending: true),
                new("bilder", true, "Kein Platz.", Open, Pending: true),
                new("dateien", true, null, Open with { Enabled = false }, Pending: true),
                new("dokumente", true, null, Open),
            ],
        };

        var page = OpenPage();

        Assert.Contains(note, Row(page, "Snippets").TextContent);
        Assert.Contains("Der letzte Versuch ist gescheitert", Row(page, "Bilder").TextContent);
        Assert.Contains("Kein Platz.", Row(page, "Bilder").TextContent);
        Assert.DoesNotContain(note, Row(page, "Dateien").TextContent);
        Assert.DoesNotContain(note, Row(page, "Dokumente").TextContent);
    }

    [Fact]
    public void Shows_rules_of_every_module()
    {
        Api.Overview = Api.Overview with
        {
            Modules = [.. Api.Overview.Modules, new("kaputt", false, "Laden fehlgeschlagen.", Open with { Enabled = false })],
        };

        var page = OpenPage();

        Assert.Equal(["Snippets", "Bilder", "Kaputt"], page.FindAll(".zeile strong").Select(s => s.TextContent));
        Assert.True(Choice(Row(page, "Snippets"), "Alle").IsChecked());
        Assert.False(Has(Row(page, "Snippets"), "anna"));
        var images = Row(page, "Bilder");
        Assert.True(Choice(images, "An").IsChecked());
        Assert.True(Choice(images, "Auswählen").IsChecked());
        Assert.Equal((true, false), (Choice(images, "familie").IsChecked(), Choice(images, "freunde").IsChecked()));
        Assert.Equal((true, false), (Choice(images, "anna").IsChecked(), Choice(images, "bert").IsChecked()));
        Assert.False(Choice(Row(page, "Kaputt"), "An").IsChecked());
        Assert.Contains("Laden fehlgeschlagen.", Row(page, "Kaputt").TextContent);
    }

    [Fact]
    public void Saving_sends_the_whole_rules()
    {
        var said = Announcements();
        var page = OpenPage();
        Choice(Row(page, "Bilder"), "bert").Change(true);
        Choice(Row(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.Contains("Gespeichert", said));
        Assert.Equal(
            [$$"""PUT /api/modules/bilder/access {"enabled":true,"everyone":false,"users":["{{Anna.Id}}","{{Bert.Id}}"],"groups":[]}"""],
            Writes);
        // Die Leiste soll gleich zeigen, was nun gilt.
        page.WaitForAssertion(() => Assert.True(Services.GetRequiredService<Rights>().Loaded));
    }

    [Fact]
    public void Switching_to_everyone_keeps_the_selection()
    {
        var page = OpenPage();
        Choice(Row(page, "Bilder"), "Alle").Change("on");

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.EndsWith(
            $$"""{"enabled":true,"everyone":true,"users":["{{Anna.Id}}"],"groups":["familie"]}""", Assert.Single(Writes)));
    }

    [Fact]
    public void Unknown_group_can_be_added()
    {
        var page = OpenPage();

        foreach (var name in new[] { "  nachbarn ", "", "   ", "nachbarn", "freunde" })
        {
            Row(page, "Bilder").QuerySelector("input[type=text]")!.Input(name);
            Row(page, "Bilder").QuerySelector("form")!.Submit();
        }

        Assert.Single(Row(page, "Bilder").QuerySelectorAll("label"), l => l.TextContent.Trim() == "nachbarn");
        // Wer eine bekannte eintippt, meint sie.
        Assert.True(Choice(Row(page, "Bilder"), "freunde").IsChecked());
        Button(Row(page, "Bilder"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.EndsWith(
            "\"groups\":[\"familie\",\"nachbarn\",\"freunde\"]}", Assert.Single(Writes)));
        Assert.False(Has(Row(page, "Snippets"), "nachbarn"));
    }

    [Fact]
    public void Groups_are_hidden_when_switched_off()
    {
        Api.Overview = Api.Overview with { GroupsEnabled = false };
        var page = OpenPage();

        Assert.False(Has(Row(page, "Bilder"), "familie"));
        Assert.Contains("Gruppen aus Authelia sind ausgeschaltet (Auth__Groups).", Row(page, "Bilder").TextContent);
        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.EndsWith("\"groups\":[\"familie\"]}", Assert.Single(Writes)));
    }

    /// <summary>Gruppen, die niemand liest, öffnen das Modul auch für niemanden.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selecting_nobody_asks_first(bool groupsEnabled)
    {
        Api.Overview = Api.Overview with { GroupsEnabled = groupsEnabled };
        var page = OpenPage();
        Choice(Row(page, "Bilder"), "anna").Change(false);
        if (groupsEnabled)
            Choice(Row(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();
        Assert.Empty(Writes);
        Assert.Contains("Dann kann niemand das Modul benutzen.", Row(page, "Bilder").TextContent);

        Button(Row(page, "Bilder"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
    }

    /// <summary>Gesperrte kommen nirgends hinein, auch mit Freigabe nicht.</summary>
    [Fact]
    public void Selecting_only_disabled_users_asks_first()
    {
        Api.Overview = Api.Overview with { Users = [Anna with { Disabled = true }, Bert] };
        var page = OpenPage();
        Choice(Row(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();

        Assert.Empty(Writes);
        Assert.Contains("Dann kann niemand das Modul benutzen.", Row(page, "Bilder").TextContent);
    }

    [Fact]
    public void Switching_off_names_the_effect()
    {
        const string effect = "Webseite, API und KI-Agenten erreichen es dann nicht mehr. Die Daten bleiben.";
        var page = OpenPage();
        Assert.DoesNotContain(effect, page.Markup);

        Choice(Row(page, "Bilder"), "An").Change(false);

        Assert.Contains(effect, Row(page, "Bilder").TextContent);
        Button(Row(page, "Bilder"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.Contains("\"enabled\":false", Assert.Single(Writes)));
    }

    [Fact]
    public void Users_with_the_same_name_show_their_id()
    {
        var second = new KnownUser(Guid.Parse("0190a000-0000-7000-8000-00000000c003"), "anna", true);
        Api.Overview = Api.Overview with { Users = [Anna, second, Bert] };

        var page = OpenPage();

        Assert.True(Choice(Row(page, "Bilder"), "anna …a001").IsChecked());
        Assert.False(Choice(Row(page, "Bilder"), "anna …c003 (gesperrt)").IsChecked());
        Assert.True(Has(Row(page, "Bilder"), "bert"));
    }

    [Fact]
    public void Failed_saving_keeps_the_input()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Geht nicht.");
        var page = OpenPage();
        Choice(Row(page, "Bilder"), "bert").Change(true);

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Geht nicht.", Row(page, "Bilder").QuerySelector("[role=alert]")!.TextContent));
        Assert.True(Choice(Row(page, "Bilder"), "bert").IsChecked());
        Assert.Null(Row(page, "Snippets").QuerySelector("[role=alert]"));
    }

    [Fact]
    public void Repeated_clicks_save_once()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.StartsWith("PUT", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = OpenPage();

        Button(Row(page, "Snippets"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
        Assert.True(Button(Row(page, "Snippets"), "Speichern").HasAttribute("disabled"));
        answer.SetResult();

        page.WaitForAssertion(() => Assert.False(Button(Row(page, "Snippets"), "Speichern").HasAttribute("disabled")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_admin_right_the_page_says_so(bool setup)
    {
        Api.User = Api.User with { Admin = false, Setup = setup };

        var page = OpenPage();

        Assert.Contains("Nur Admins verwalten Module.", page.Find(".hinweis").TextContent);
        Assert.Contains("toolbox user admin <name>", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll(".zeile"));
        // Wer die Einrichtung vor sich hat, braucht keinen Befehl.
        Assert.Equal(setup, page.FindAll("a[href=setup]").Count == 1);
    }
}
