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
        var page = Open();
        Api.Delay = _ => gate.Task;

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
        var page = Open();
        Api.Delay = _ => gate.Task;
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
    public void Switched_off_module_does_not_count_as_deleted()
    {
        Api.Add("eins");
        var page = Open();
        Expand(page);
        // Ein abgeschaltetes Modul nennt der Server nicht mehr.
        Api.Module = new("dateien", false);

        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();

        page.WaitForAssertion(() => Assert.Contains("Gelöscht wurde nichts.", page.Find("[role=alert]").TextContent));
        Assert.True(HasButton(page, "Löschen"));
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
        Assert.Equal(3, Api.Requests.Count(r => r.StartsWith("GET /api/snippets?", StringComparison.Ordinal)));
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
        Assert.Equal([DraftKey, $"{Api.User.Id}\nhalb getippt"], JSInterop.Invocations["sessionStorage.setItem"].Single().Arguments);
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
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult($"{Api.User.Id}\nhalb\ngetippt");

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal("halb\ngetippt", Draft(page)));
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

    [Fact]
    public void Draft_of_someone_else_is_deleted()
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult($"{Guid.NewGuid()}\ngeheim");

        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(1, Calls("sessionStorage.removeItem")));
        Assert.DoesNotContain("geheim", Draft(page) ?? "");
    }

    [Fact]
    public void Text_typed_before_the_draft_is_back_is_kept_too()
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult($"{Api.User.Id}\nalt");
        var gate = new TaskCompletionSource();
        Api.Delay = request => request == "GET /api/me" ? gate.Task : Task.CompletedTask;
        var page = Open();

        Type(page, "neu");
        gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal("alt\n\nneu", Draft(page)));
    }

    [Fact]
    public void Draft_waits_while_nobody_is_signed_in()
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult($"{Api.User.Id}\nalt");
        Api.SessionEnded = true;

        var page = Render<Snippets>();

        page.WaitForAssertion(() => Assert.EndsWith("/login?returnUrl=%2F", Address, StringComparison.Ordinal));
        Assert.Equal(0, Calls("sessionStorage.removeItem"));
        Assert.Equal(0, Calls("sessionStorage.setItem"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void Clocks_may_differ(int serverAheadSeconds)
    {
        Api.ClockOffset = TimeSpan.FromSeconds(serverAheadSeconds);
        var snippet = Api.Add("fest", age: TimeSpan.FromSeconds(1), pinned: true);
        var page = Open();
        Type(page, "neu");
        Button(page, "Speichern").Click();
        page.WaitForAssertion(() => Assert.Equal(2, Rows(page).Count));
        Expand(page);
        Button(page, "Lösen").Click();

        page.WaitForAssertion(() => Assert.Equal(
            ["gerade eben, noch 7 Tage", "gerade eben, noch 7 Tage"], page.FindAll(".wann").Select(w => w.TextContent)));
        Assert.False(Api.Snippets.Single(s => s.Id == snippet.Id).Pinned);
    }

    [Theory]
    [InlineData("6.00:00:30", "vor 6 Tagen, noch 24 Std.")]
    [InlineData("5.23:59:30", "vor 6 Tagen, noch 24 Std.")]
    [InlineData("6.23:00:30", "vor 7 Tagen, noch 60 Min.")]
    [InlineData("6.22:59:30", "vor 7 Tagen, noch 61 Min.")]
    public void Tolerance_gives_no_odd_words(string age, string expected)
    {
        Api.Add("text", age: TimeSpan.Parse(age));

        Assert.Equal(expected, Open().Find(".wann").TextContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deleting_waits_for_a_running_change(bool rename)
    {
        Api.Add("eins");
        var page = Open();
        Expand(page);
        var gate = new TaskCompletionSource();
        Api.Delay = request => request.StartsWith("PATCH", StringComparison.Ordinal) ? gate.Task : Task.CompletedTask;

        if (rename)
            page.Find(".zeile input").Change("Titel");
        else
            Button(page, "Anpinnen").Click();
        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();
        Assert.DoesNotContain(Api.Requests, r => r.StartsWith("DELETE", StringComparison.Ordinal));
        gate.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Noch keine Snippets.", page.Markup));
        Assert.Empty(Api.Snippets);
    }

    [Fact]
    public async Task Answer_for_a_row_that_is_gone_is_ignored()
    {
        Api.Add("eins");
        Api.Add("zwei");
        var page = Open();
        Expand(page);
        var gate = new TaskCompletionSource();
        Api.Delay = request => request.StartsWith("PATCH", StringComparison.Ordinal) ? gate.Task : Task.CompletedTask;
        page.Find(".zeile input").Change("Titel");
        Expand(page);
        Api.Snippets.RemoveAt(0);
        await Return(page);
        Assert.Equal(["zwei"], Previews(page));

        gate.SetResult();

        await Return(page);
        Assert.Equal(["zwei"], Previews(page));
    }

    [Theory]
    [InlineData("Anpinnen")]
    [InlineData("Kopieren")]
    public void Rejected_title_keeps_its_reason_until_it_is_saved(string next)
    {
        const string reason = "Erlaubt sind höchstens 200 Zeichen.";
        Api.Add("text", "Alt");
        JSInterop.SetupVoid("toolbox.copy", _ => true).SetVoidResult();
        var page = Open();
        Expand(page);
        Api.WriteError = (HttpStatusCode.BadRequest, reason);
        page.Find(".zeile input").Change("zu lang");
        page.WaitForAssertion(() => Assert.Equal(reason, page.Find(".bearbeiten [role=alert]").TextContent));
        Api.WriteError = null;

        Button(page, next).Click();
        page.WaitForAssertion(() => Assert.True(HasButton(page, next == "Anpinnen" ? "Lösen" : "Kopiert")));

        Assert.Equal(reason, page.Find(".bearbeiten [role=alert]").TextContent);
        // Auch zu- und wieder aufgeklappt gehören Meldung und Text zusammen.
        Expand(page);
        Expand(page);
        Assert.Equal(reason, page.Find(".bearbeiten [role=alert]").TextContent);
        Assert.Equal("zu lang", page.Find(".zeile input").GetAttribute("value"));

        page.Find(".zeile input").Change("kurz");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=alert]")));
        Assert.Equal("kurz", page.Find(".zeile strong").TextContent);
    }

    /// <summary>Der Tab wird wieder sichtbar.</summary>
    private Task Return(IRenderedComponent<Snippets> page)
    {
        var watcher = (DotNetObjectReference<Snippets>)JSInterop.Invocations["toolbox.watch"].Single().Arguments[0]!;
        return page.InvokeAsync(watcher.Value.ReloadAsync);
    }

    [Fact]
    public async Task Coming_back_shows_what_others_sent()
    {
        Api.Add("alt");
        var page = Open();
        Api.Snippets.Insert(0, Api.Add("vom anderen Rechner"));
        Api.Snippets.RemoveAt(2);

        await Return(page);

        Assert.Equal(["vom anderen Rechner", "alt"], Previews(page));
        Assert.Equal(1, Calls("toolbox.restore"));
    }

    [Fact]
    public async Task Coming_back_disturbs_nothing()
    {
        for (var i = 0; i < 120; i++)
            Api.Add($"Text {i}", age: TimeSpan.FromMinutes(i + 1));
        var page = Open();
        Button(page, "Mehr laden").Click();
        Type(page, "Entwurf");
        Expand(page, 1);
        page.Find(".zeile input").Input("halber Tit");
        var gate = new TaskCompletionSource();
        Api.Delay = _ => gate.Task;
        // Der andere Rechner hat inzwischen auch diesen Titel geändert.
        Api.Snippets[1] = Api.Snippets[1] with { Title = "Von dort" };
        Api.Snippets.Insert(0, Api.Add("neu"));
        Api.Snippets.RemoveAt(121);

        var reload = Return(page);
        Assert.Empty(page.FindAll(".laden"));
        Assert.Equal(100, Rows(page).Count);
        gate.SetResult();
        await reload;

        Assert.Equal(100, Rows(page).Count);
        Assert.Equal("Entwurf", Draft(page));
        Assert.Equal("true", Button(Rows(page)[2], "Mehr").GetAttribute("aria-expanded"));
        Assert.Equal("halber Tit", page.Find(".zeile input").GetAttribute("value"));
        Assert.Equal("Von dort", page.Find(".zeile strong").TextContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Row_in_use_never_disappears_when_coming_back(bool open)
    {
        for (var i = 0; i < 50; i++)
            Api.Add($"Text {i}", age: TimeSpan.FromMinutes(i + 1));
        var page = Open();
        if (open)
            Expand(page, 49);
        else
            FocusedRow(Api.Snippets[49].Id);
        // Erst rutscht sie aus dem gezeigten Teil, dann löscht sie jemand.
        Api.Snippets.Insert(0, Api.Add("neu"));
        Api.Snippets.RemoveAt(51);

        await Return(page);
        Assert.Equal("Text 49", Previews(page)[^1]);
        Api.Snippets.RemoveAt(50);
        await Return(page);
        Assert.Equal("Text 49", Previews(page)[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_reload_stays_quiet(bool sessionEnded)
    {
        Api.Add("alt");
        var page = Open();
        Type(page, "Entwurf");
        Api.SessionEnded = sessionEnded;
        if (!sessionEnded)
            Api.Module = new ModuleInfo("snippets", false);

        await Return(page);

        Assert.Equal(["alt"], Previews(page));
        Assert.Empty(page.FindAll("[role=alert], .hinweis"));
        Assert.Equal("http://localhost/", Address);
        Assert.Equal(0, Calls("sessionStorage.setItem"));
    }

    [Fact]
    public async Task Coming_back_repairs_a_failed_first_load()
    {
        Api.Add("alt");
        Api.Delay = _ => throw new HttpRequestException();
        var page = Open();
        Assert.Single(page.FindAll(".kasten [role=alert]"));
        Api.Delay = _ => Task.CompletedTask;

        await Return(page);

        Assert.Equal(["alt"], Previews(page));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public async Task Older_answer_never_replaces_a_newer_one()
    {
        Api.Add("alt");
        var page = Open();
        var slow = new TaskCompletionSource();
        Api.Delay = _ => slow.Task;
        var first = Return(page);
        Api.Snippets.Insert(0, Api.Add("neu"));
        Api.Snippets.RemoveAt(2);
        Api.Delay = _ => Task.CompletedTask;

        await Return(page);
        slow.SetResult();
        await first;

        Assert.Equal(["neu", "alt"], Previews(page));
    }

    [Fact]
    public async Task Reload_overtaken_by_saving_does_not_hide_the_new_snippet()
    {
        Api.Add("alt");
        var page = Open();
        var slow = new TaskCompletionSource();
        Api.Delay = _ => slow.Task;
        var reload = Return(page);
        Api.Delay = _ => Task.CompletedTask;
        Type(page, "neu");
        Button(page, "Speichern").Click();
        page.WaitForAssertion(() => Assert.Equal(["neu", "alt"], Previews(page)));

        slow.SetResult();
        await reload;

        Assert.Equal(["neu", "alt"], Previews(page));
    }

    [Fact]
    public async Task Saved_snippet_already_in_the_reloaded_list_is_not_doubled()
    {
        var page = Open();
        var slow = new TaskCompletionSource();
        Api.Delay = request => request.StartsWith("POST", StringComparison.Ordinal) ? slow.Task : Task.CompletedTask;
        Type(page, "neu");
        Button(page, "Speichern").Click();
        await Return(page);
        Assert.Equal(["neu"], Previews(page));

        slow.SetResult();

        page.WaitForAssertion(() => Assert.Equal("", Draft(page)));
        Assert.Equal(["neu"], Previews(page));
    }

    [Fact]
    public async Task Listener_is_removed_with_the_page()
    {
        Open();

        await DisposeComponentsAsync();

        Assert.Equal(1, Calls("toolbox.unwatch"));
    }

    [Fact]
    public void Results_are_announced()
    {
        for (var i = 0; i < 60; i++)
            Api.Add($"Text {i}");
        JSInterop.SetupVoid("toolbox.copy", _ => true).SetVoidResult();
        var said = Announcements();
        var page = Open();

        Button(Rows(page)[0], "Kopieren").Click();
        page.WaitForAssertion(() => Assert.Equal(["Kopiert"], said));
        Type(page, "neu");
        Button(page, "Speichern").Click();
        page.WaitForAssertion(() => Assert.Equal("Gespeichert", said[^1]));
        Button(page, "Mehr laden").Click();
        Assert.Equal("61 von 61 Snippets sichtbar", said[^1]);
        Expand(page);
        Button(page, "Löschen").Click();
        Button(page, "Löschen").Click();
        page.WaitForAssertion(() => Assert.Equal("Gelöscht", said[^1]));
        Assert.Equal(4, said.Count);
    }

    [Fact]
    public void Buttons_say_which_snippet_they_belong_to()
    {
        Api.Add("ohne Titel");
        Api.Add("mit Titel", "WLAN");
        var page = Open();

        foreach (var (row, expected) in new[] { (0, "ohne Titel"), (1, "WLAN") })
        {
            Expand(page, row);
            Button(page, "Löschen").Click();
            var buttons = Rows(page)[row].QuerySelectorAll("button");
            Assert.Equal(5, buttons.Length);
            Assert.All(buttons, b => Assert.Equal(
                expected, page.Find("#" + b.GetAttribute("aria-describedby")).TextContent));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Focus_moves_after_deleting_only_from_the_deleted_row(bool stillThere)
    {
        var snippet = Api.Add("eins");
        Api.Add("zwei");
        var page = Open();
        Expand(page);
        Button(page, "Löschen").Click();
        FocusedRow(stillThere ? snippet.Id : Api.Snippets[1].Id);
        var gate = new TaskCompletionSource();
        Api.Delay = _ => gate.Task;
        Button(page, "Löschen").Click();
        // Erst auf "Abbrechen", dann zurück auf "Löschen".
        page.WaitForAssertion(() => Assert.Equal(2, Calls("Blazor._internal.domWrapper.focus")));

        gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal(["zwei"], Previews(page)));
        page.WaitForAssertion(() => Assert.Equal(
            stillThere ? 3 : 2, Calls("Blazor._internal.domWrapper.focus")));
    }
}
