using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class SnippetsPageTests : WebTest
{
    private IRenderedComponent<Snippets> Open()
    {
        var page = Render<Snippets>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<Snippets> page) => page.FindAll(".zeile");

    private static string[] Previews(IRenderedComponent<Snippets> page)
        => [.. page.FindAll(".vorschau").Select(p => p.TextContent)];

    private static void Expand(IRenderedComponent<Snippets> page, int row = 0)
        => Button(Rows(page)[row], "Mehr").Click();

    private static void Type(IRenderedComponent<Snippets> page, string text) => page.Find("#neu").Input(text);

    private static string? Draft(IRenderedComponent<Snippets> page) => page.Find("#neu").GetAttribute("value");

    [Fact]
    public void Pinned_come_first_then_the_newest()
    {
        Api.Add("neu", age: TimeSpan.FromMinutes(2));
        Api.Add("alt", age: TimeSpan.FromDays(2));
        Api.Add("fest", "WLAN Gäste", TimeSpan.FromDays(30), pinned: true);

        var page = Open();

        Assert.Equal(["fest", "neu", "alt"], Previews(page));
        Assert.Equal("WLAN Gäste", Rows(page)[0].QuerySelector("strong")!.TextContent);
        Assert.NotNull(Rows(page)[0].QuerySelector("svg.nadel"));
        Assert.Null(Rows(page)[1].QuerySelector("strong"));
        Assert.Null(Rows(page)[1].QuerySelector("svg.nadel"));
    }

    [Theory]
    [InlineData("00:00:20", "gerade eben, noch 7 Tage")]
    [InlineData("00:02:30", "vor 2 Min., noch 7 Tage")]
    [InlineData("03:10:00", "vor 3 Std., noch 7 Tage")]
    [InlineData("1.02:00:00", "gestern, noch 6 Tage")]
    [InlineData("1.23:00:00", "vor 2 Tagen, noch 6 Tage")]
    [InlineData("5.02:00:00", "vor 5 Tagen, noch 2 Tage")]
    [InlineData("6.20:30:00", "vor 7 Tagen, noch 4 Std.")]
    [InlineData("6.23:49:30", "vor 7 Tagen, noch 11 Min.")]
    [InlineData("7.00:00:01", "vor 7 Tagen, abgelaufen")]
    public void Times_are_relative(string age, string expected)
    {
        Api.Add("text", age: TimeSpan.Parse(age));

        Assert.Equal(expected, Open().Find(".wann").TextContent);
    }

    [Fact]
    public void Pinned_have_no_time()
    {
        Api.Add("text", age: TimeSpan.FromDays(3), pinned: true);

        Assert.Equal("angepinnt", Open().Find(".wann").TextContent);
    }

    [Fact]
    public void Empty_list_says_what_to_do()
    {
        var page = Open();

        Assert.Contains("Noch keine Snippets. Füg oben einen Text ein und speichere ihn.", page.Markup);
    }

    [Fact]
    public void Markup_in_a_snippet_is_only_text()
    {
        const string script = "<script>alert(1)</script>";
        Api.Add(script, "<b>fett</b>");

        var page = Open();

        Assert.Equal(script, Assert.Single(Previews(page)));
        Assert.Equal("<b>fett</b>", page.Find(".zeile strong").TextContent);
        Assert.Empty(page.FindAll("script, b"));
    }

    [Fact]
    public void Saving_adds_the_snippet_and_empties_the_field()
    {
        Api.Add("alt", age: TimeSpan.FromHours(1));
        Api.Add("fest", age: TimeSpan.FromDays(9), pinned: true);
        var page = Open();
        var text = new string('x', 300);

        Type(page, text);
        Button(page, "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal(["fest", text[..200], "alt"], Previews(page)));
        Assert.Equal("", Draft(page));
        Assert.Equal(text, Api.Snippets[0].Content);
        Assert.Equal("gerade eben, noch 7 Tage", Rows(page)[1].QuerySelector(".wann")!.TextContent);
    }

    [Fact]
    public void Nothing_is_saved_without_text()
    {
        var page = Open();

        Type(page, " \n");
        Button(page, "Speichern").Click();

        Assert.DoesNotContain(Api.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public void Failed_saving_keeps_the_text_and_shows_the_reason()
    {
        Api.WriteError = (HttpStatusCode.RequestEntityTooLarge, "Ein Snippet darf höchstens 1 MiB Text enthalten.");
        var page = Open();

        Type(page, "wichtig");
        Button(page, "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Ein Snippet darf höchstens 1 MiB Text enthalten.", page.Find(".neu [role=alert]").TextContent));
        Assert.Equal("wichtig", Draft(page));

        Api.WriteError = null;
        Button(page, "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal(["wichtig"], Previews(page)));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Saving_twice_at_once_saves_once_and_keeps_what_was_typed_meanwhile()
    {
        var gate = new TaskCompletionSource();
        Api.Gate = gate.Task;
        var page = Open();

        Type(page, "eins");
        Button(page, "Speichern").Click();
        Button(page, "Speichern").Click();
        Type(page, "eins und zwei");
        gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal(["eins"], Previews(page)));
        Assert.Equal("eins und zwei", Draft(page));
        Assert.Single(Api.Snippets);
    }

    [Fact]
    public void Title_can_be_set_and_removed()
    {
        var snippet = Api.Add("text", "Alt");
        var page = Open();
        Expand(page);

        page.Find(".zeile input").Change("  Neu ");
        page.WaitForAssertion(() => Assert.Equal("Neu", page.Find(".zeile strong").TextContent));
        page.Find(".zeile input").Change("");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".zeile strong")));

        Assert.Null(Api.Snippets.Single(s => s.Id == snippet.Id).Title);
    }

    [Fact]
    public void Rejected_title_stays_in_the_field_with_the_reason()
    {
        Api.Add("text", "Alt");
        Api.WriteError = (HttpStatusCode.BadRequest, "Erlaubt sind höchstens 200 Zeichen.");
        var page = Open();
        Expand(page);

        page.Find(".zeile input").Change("zu lang");

        page.WaitForAssertion(() => Assert.Equal(
            "Erlaubt sind höchstens 200 Zeichen.", page.Find(".zeile [role=alert]").TextContent));
        Assert.Equal("Alt", page.Find(".zeile strong").TextContent);
        Assert.Equal("true", Button(page, "Mehr").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Pinning_moves_to_the_top_and_releasing_restarts_the_time()
    {
        Api.Add("neu");
        Api.Add("alt", age: TimeSpan.FromDays(6));
        var page = Open();

        Expand(page, 1);
        Button(page, "Anpinnen").Click();
        page.WaitForAssertion(() => Assert.Equal(["alt", "neu"], Previews(page)));
        Assert.Equal("angepinnt", Rows(page)[0].QuerySelector(".wann")!.TextContent);

        Button(page, "Lösen").Click();
        page.WaitForAssertion(() => Assert.Equal(["neu", "alt"], Previews(page)));
        Assert.Equal("vor 6 Tagen, noch 7 Tage", Rows(page)[1].QuerySelector(".wann")!.TextContent);
    }

    [Fact]
    public void Title_and_pin_right_after_each_other_both_count()
    {
        Api.Add("text");
        var gate = new TaskCompletionSource();
        Api.Gate = gate.Task;
        var page = Open();
        Expand(page);

        // So klickt man aus dem Titelfeld heraus: erst "change", dann sofort der Knopf.
        page.Find(".zeile input").Change("Titel");
        Button(page, "Anpinnen").Click();
        gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal("angepinnt", page.Find(".wann").TextContent));
        Assert.Equal("Titel", page.Find(".zeile strong").TextContent);
    }

    [Fact]
    public void Only_one_row_is_open()
    {
        Api.Add("eins");
        Api.Add("zwei");
        var page = Open();
        Assert.Empty(page.FindAll(".zeile input"));

        Expand(page, 0);
        Expand(page, 1);

        Assert.Equal(["false", "true"], Rows(page).Select(r => Button(r, "Mehr").GetAttribute("aria-expanded")));
        Expand(page, 1);
        Assert.Empty(page.FindAll(".zeile input"));
    }

    [Fact]
    public void Deleting_asks_first()
    {
        Api.Add("eins");
        Api.Add("zwei");
        var page = Open();
        Expand(page);

        Button(page, "Löschen").Click();
        Assert.Contains("Wirklich löschen?", page.Markup);
        Button(page, "Abbrechen").Click();
        Assert.DoesNotContain("Wirklich löschen?", page.Markup);
        Assert.Equal(2, Api.Snippets.Count);

        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();

        page.WaitForAssertion(() => Assert.Equal(["zwei"], Previews(page)));
        Assert.Equal("zwei", Assert.Single(Api.Snippets).Content);
    }

    [Fact]
    public void Already_deleted_elsewhere_counts_as_deleted()
    {
        Api.Add("eins");
        var page = Open();
        Api.Snippets.Clear();

        Expand(page);
        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();

        page.WaitForAssertion(() => Assert.Contains("Noch keine Snippets.", page.Markup));
    }

    [Fact]
    public void Failed_deleting_keeps_the_row_with_the_reason()
    {
        Api.Add("eins");
        Api.WriteError = (HttpStatusCode.ServiceUnavailable, "Gerade nicht.");
        var page = Open();
        Expand(page);

        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();

        page.WaitForAssertion(() => Assert.Equal("Gerade nicht.", page.Find(".zeile [role=alert]").TextContent));
        Assert.True(HasButton(page, "Löschen"));
    }

    [Fact]
    public void Fifty_are_shown_until_more_are_wanted()
    {
        for (var i = 0; i < 119; i++)
            Api.Add($"Text {i}", age: TimeSpan.FromMinutes(i));
        Api.Add("fest", age: TimeSpan.FromDays(99), pinned: true);
        var page = Open();

        Assert.Equal(50, Rows(page).Count);
        // Auch das älteste Angepinnte steht gleich oben.
        Assert.Equal("fest", Previews(page)[0]);

        Button(page, "Mehr laden").Click();
        Assert.Equal(100, Rows(page).Count);
        Button(page, "Mehr laden").Click();
        Assert.Equal(120, Rows(page).Count);
        Assert.False(HasButton(page, "Mehr laden"));
    }

    [Fact]
    public void All_pages_of_the_api_are_read()
    {
        for (var i = 0; i < 401; i++)
            Api.Add($"Text {i}");
        Api.Add("fest", age: TimeSpan.FromDays(99), pinned: true);

        Assert.Equal("fest", Previews(Open())[0]);
        Assert.Equal(3, Api.Requests.Count);
    }

    [Fact]
    public async Task Copying_hands_over_the_whole_content()
    {
        var text = new string('x', 5000) + "Ende";
        Api.Add(text);
        var copy = JSInterop.SetupVoid("toolbox.copy", _ => true);
        var page = Open();

        Button(page, "Kopieren").Click();

        // Der Browser wird im Klick aufgerufen und holt den Inhalt erst danach: sonst verbietet es Safari.
        var source = ((DotNetObjectReference<ClipboardSource>)Assert.Single(copy.Invocations).Arguments[0]!).Value;
        Assert.DoesNotContain(Api.Requests, r => r.EndsWith("/raw", StringComparison.Ordinal));
        Assert.Equal(text, await source.ReadAsync());
        Assert.False(HasButton(page, "Kopiert"));

        copy.SetVoidResult();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Kopiert")));
        Clock.Advance(TimeSpan.FromSeconds(2));
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Kopieren")));
    }

    [Fact]
    public void Refused_copying_says_so()
    {
        Api.Add("text");
        JSInterop.SetupVoid("toolbox.copy", _ => true).SetException(new JSException("NotAllowedError"));
        var page = Open();

        Button(page, "Kopieren").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Der Browser hat das nicht erlaubt.", page.Find(".zeile [role=alert]").TextContent));
        Assert.False(HasButton(page, "Kopiert"));
    }

    [Fact]
    public async Task Copying_something_gone_shows_the_reason_of_the_api()
    {
        Api.Add("text");
        var copy = JSInterop.SetupVoid("toolbox.copy", _ => true);
        var page = Open();
        Api.Snippets.Clear();

        Button(page, "Kopieren").Click();
        var source = ((DotNetObjectReference<ClipboardSource>)copy.Invocations.Single().Arguments[0]!).Value;
        await Assert.ThrowsAsync<ToolboxException>(source.ReadAsync);
        copy.SetException(new JSException("aus .NET"));

        page.WaitForAssertion(() => Assert.Equal(
            "Das gibt es nicht oder nicht mehr.", page.Find(".zeile [role=alert]").TextContent));
    }

    [Fact]
    public void Inactive_module_is_a_hint_and_no_error()
    {
        Api.Module = new ModuleInfo("snippets", false, "Migration fehlgeschlagen");

        var page = Open();

        Assert.Contains("Das Modul „snippets“ ist nicht aktiv.", page.Find(".hinweis").TextContent);
        Assert.Contains("Migration fehlgeschlagen", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll("[role=alert], textarea"));
    }

    [Fact]
    public void Ended_session_leads_to_login_and_keeps_the_draft()
    {
        var page = Open();
        Type(page, "halb getippt");
        Api.SessionEnded = true;

        Button(page, "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal("http://localhost/login?returnUrl=%2F", Address));
        Assert.Equal([DraftKey, "halb getippt"], JSInterop.Invocations["sessionStorage.setItem"].Single().Arguments);
    }

    [Fact]
    public void Text_too_large_to_keep_stays_on_the_page()
    {
        JSInterop.SetupVoid("sessionStorage.setItem", _ => true).SetException(new JSException("QuotaExceededError"));
        var page = Open();
        Type(page, "riesig");
        Api.SessionEnded = true;

        Button(page, "Speichern").Click();

        page.WaitForAssertion(() => Assert.Contains("in einem neuen Tab", page.Find(".neu [role=alert]").TextContent));
        Assert.Equal("http://localhost/", Address);
        Assert.Equal("riesig", Draft(page));
    }

    [Fact]
    public void Draft_returns_after_login_and_is_removed_from_the_browser()
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult("halb getippt");

        var page = Open();

        Assert.Equal("halb getippt", Draft(page));
        Assert.Equal(1, Calls("sessionStorage.removeItem"));
    }

    [Fact]
    public async Task Draft_survives_a_look_at_the_other_page()
    {
        var page = Open();
        Type(page, "halb getippt");
        await DisposeComponentsAsync();

        Assert.Equal("halb getippt", Draft(Open()));
    }
}
