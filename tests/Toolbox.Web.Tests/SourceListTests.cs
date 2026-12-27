using System.Net;
using AngleSharp.Dom;
using Bunit;
using Toolbox.Client;
using Toolbox.Web.Components;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Quellen auf der Seite „Module“ eintragen und entfernen.</summary>
public sealed class SourceListTests : WebTest
{
    private const string Berta = "https://github.com/berta/toolbox-wetter";

    public SourceListTests()
    {
        Api.User = Api.User with { Admin = true };
        Show(Own);
    }

    private SourceView Own => new(null, false, "Katalog der Toolbox", Clock.GetUtcNow(), null, [], []);

    private SourceView Foreign => new(Berta, false, Berta[8..], Clock.GetUtcNow().AddHours(-3), null, [], ["Wetter"]);

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Theory]
    [InlineData(0, "Hinzugefügt. Dort gibt es noch keine Module.")]
    [InlineData(2, "Hinzugefügt. Dort gibt es: M1, M2.")]
    [InlineData(5, "Hinzugefügt. Dort gibt es: M1, M2, M3, M4, M5.")]
    [InlineData(12, "Hinzugefügt. Dort gibt es: M1, M2, M3, M4, M5 und 7 weitere.")]
    public void Adding_says_what_is_there(int count, string sentence)
    {
        var said = Announcements();
        Api.OnAdd = address => Foreign with { Address = address, Offers = [.. Enumerable.Range(1, count).Select(i => $"M{i}")] };
        var page = OpenPage();

        Field(page).Input(Berta);
        page.Find(".quellen form").Submit();

        page.WaitForAssertion(() => Assert.Contains(sentence, Flat(page.Find(".quellen"))));
        page.WaitForAssertion(() => Assert.Contains(sentence, said));
        Assert.Equal([$$"""POST /api/modules/catalog/sources {"address":"{{Berta}}"}"""], Writes);
        Assert.Contains("github.com/berta/toolbox-wetter zuletzt gefragt vor 3 Std.", Flat(page.Find(".quellen")));
        Assert.Equal("", Field(page).GetAttribute("value") ?? "");
        page.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public void Waiting_is_visible_and_sends_only_once()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.StartsWith("POST", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = OpenPage();
        Field(page).Input(Berta);
        page.Find(".quellen form").Submit();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Liest …")));
        Assert.True(Field(page).HasAttribute("readonly"));
        page.Find(".quellen form").Submit();
        answer.SetResult();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Hinzufügen")));
        Assert.Single(Writes);
    }

    /// <summary>Das Lesen kann dauern. Danach gibt es das Feld nicht mehr, und Fokus darauf wäre ein Fehler.</summary>
    [Theory]
    [InlineData("Hinzufügen")]
    [InlineData("Entfernen")]
    public async Task Leaving_the_page_meanwhile_is_no_error(string what)
    {
        Show(Own, Foreign);
        var answer = new TaskCompletionSource();
        var arrived = new TaskCompletionSource();
        var page = OpenPage();
        Api.Delay = async line =>
        {
            if (line.StartsWith("POST", StringComparison.Ordinal))
                await answer.Task;
            else if (line.StartsWith("GET /api/me", StringComparison.Ordinal))
                arrived.TrySetResult();
        };
        if (what == "Hinzufügen")
        {
            Field(page).Input("https://example.com/x");
            page.Find(".quellen form").Submit();
        }
        else
        {
            Button(page.Find(".quellen"), what).Click();
            Button(page.Find(".quellen"), what).Click();
        }
        page.WaitForAssertion(() => Assert.Single(Writes));
        int Focused() => JSInterop.Invocations.Count(call => call.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
        var before = Focused();

        await DisposeComponentsAsync();
        answer.SetResult();

        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(before, Focused());
    }

    [Fact]
    public void Refused_address_stays_in_the_field_with_the_reason()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Dort liegt keine <b>toolbox.json</b>.");
        var page = OpenPage();
        Field(page).Input(Berta);
        page.Find(".quellen form").Submit();

        page.WaitForAssertion(() => Assert.Equal("Dort liegt keine <b>toolbox.json</b>.", page.Find(".quellen [role=alert]").TextContent));
        Assert.Equal(Berta, Field(page).GetAttribute("value"));
        Assert.Equal(page.Find(".quellen [role=alert]").Id, Field(page).GetAttribute("aria-describedby"));
        Assert.Equal("true", Field(page).GetAttribute("aria-invalid"));

        Api.WriteError = null;
        page.Find(".quellen form").Submit();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".quellen [role=alert]")));
        Assert.False(Field(page).HasAttribute("aria-invalid"));
    }

    [Fact]
    public void Empty_field_sends_nothing()
    {
        var page = OpenPage();
        page.Find(".quellen form").Submit();
        Field(page).Input("   ");
        page.Find(".quellen form").Submit();
        Assert.Empty(Writes);
    }

    [Fact]
    public void Removing_asks_first_and_moves_the_focus()
    {
        Show(Own, Foreign);
        var said = Announcements();
        var page = OpenPage();
        Assert.Single(page.FindAll(".quellen button"), button => button.TextContent.Trim() == "Entfernen");

        Button(page.Find(".quellen"), "Entfernen").Click();
        Assert.Contains("Module von dort laufen weiter, bekommen aber keine Updates mehr.", page.Find(".quellen").TextContent);
        Assert.Empty(Writes);
        Button(page.Find(".quellen"), "Entfernen").Click();

        page.WaitForAssertion(() => Assert.DoesNotContain("berta", page.Find(".quellen").TextContent));
        Assert.Equal([$$"""POST /api/modules/catalog/sources/remove {"address":"{{Berta}}"}"""], Writes);
        page.WaitForAssertion(() => Assert.Contains("Entfernt", said));
        var list = page.FindComponent<SourceList>().Instance;
        page.WaitForAssertion(() => Assert.Equal(
            typeof(SourceList).GetField("_heading", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(list),
            JSInterop.Invocations.Last(call => call.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase)).Arguments[0]));
    }

    [Fact]
    public void Failed_removal_says_why()
    {
        Show(Own, Foreign);
        var page = OpenPage();
        Button(page.Find(".quellen"), "Entfernen").Click();
        Api.WriteError = (HttpStatusCode.Conflict, "Kaputt.");
        Button(page.Find(".quellen"), "Entfernen").Click();
        page.WaitForAssertion(() => Assert.Equal("Kaputt.", page.Find(".quellen [role=alert]").TextContent));
        Assert.Contains("berta", page.Find(".quellen").TextContent);
    }

    [Fact]
    public void Switched_off_addresses_are_shown_and_can_be_removed()
    {
        Show(Own, Foreign with { Error = "Alt." });
        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { AllowCommunity = false } };
        var page = OpenPage();
        var text = Flat(page.Find(".quellen"));
        Assert.Contains("github.com/berta/toolbox-wetter wird nicht gefragt", text);
        Assert.DoesNotContain("Alt.", text);
        Assert.Contains("Module aus fremden Repositories erlaubt der Betreiber mit Modules__AllowCommunity=true.", text);
        Assert.Empty(page.FindAll(".quellen input"));
        Assert.True(HasButton(page, "Entfernen"));
        Assert.True(HasButton(page, "Nach Updates suchen"));

        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Sources = [Foreign] } };
        page = OpenPage();
        // Gefragt wird jetzt niemand mehr.
        Assert.False(HasButton(page, "Nach Updates suchen"));
    }

    [Fact]
    public void Unreadable_file_is_named_instead_of_the_field()
    {
        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Error = "quellen.json ist nicht lesbar." } };
        var page = OpenPage();
        Assert.Contains("quellen.json ist nicht lesbar.", page.Find(".quellen .fehler").TextContent);
        Assert.Empty(page.FindAll(".quellen input"));
    }

    [Fact]
    public void Errors_stand_at_their_source_and_are_announced_together()
    {
        Show(Own, Foreign);
        Api.OnRefresh = catalog => catalog with { Sources = [Own with { Error = "Keine Verbindung." }, Foreign with { Error = "503", Home = true }] };
        var said = Announcements();
        var page = OpenPage();
        Button(page, "Nach Updates suchen").Click();
        page.WaitForAssertion(() => Assert.Contains("Katalog der Toolbox: Keine Verbindung. github.com/berta/toolbox-wetter: 503", said));
        var rows = page.FindAll(".quellen li.zeile");
        Assert.Equal("Keine Verbindung.", rows[0].QuerySelector(".fehler")!.TextContent);
        Assert.Equal("503", rows[1].QuerySelector(".fehler")!.TextContent);
        Assert.Contains("im Heimnetz", rows[1].TextContent);
        Assert.DoesNotContain("im Heimnetz", rows[0].TextContent);
    }

    [Fact]
    public void Text_from_a_source_stays_text()
    {
        const string evil = "<img src=x onerror=alert(1)>\u202Egpj.exe";
        Api.OnAdd = _ => Foreign with { Title = evil, Error = evil, Problems = [evil], Offers = [evil] };
        var page = OpenPage();
        Field(page).Input(Berta);
        page.Find(".quellen form").Submit();
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll(".quellen bdi").Count(text => text.TextContent == evil)));
        Assert.Empty(page.FindAll("img"));
        Assert.Equal(4, page.Find(".quellen").TextContent.Split(evil).Length - 1);
    }

    private IRenderedComponent<Modules> OpenPage()
    {
        var page = Render<Modules>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    private void Show(params SourceView[] sources)
        => Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Sources = sources } };

    private static IElement Field(IRenderedComponent<Modules> page) => page.Find(".quellen input");

    private static string Flat(IElement element)
        => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
