using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class TokensPageTests : WebTest
{
    private IRenderedComponent<Tokens> Open()
    {
        var page = Render<Tokens>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    private static void Create(IRenderedComponent<Tokens> page, string name)
    {
        page.Find("input").Input(name);
        page.Find("form").Submit();
    }

    [Fact]
    public void Tokens_show_when_they_expire()
    {
        Api.AddToken("MacBook", TimeSpan.FromDays(88) - TimeSpan.FromHours(1));
        Api.AddToken("Alt", TimeSpan.FromDays(-1));

        var page = Open();

        Assert.Equal(["MacBook", "Alt"], page.FindAll(".zeile strong").Select(n => n.TextContent));
        Assert.Equal(
            ["Snippets, läuft in 88 Tagen ab", "Snippets, abgelaufen"],
            page.FindAll(".zeile .nebentext").Select(n => n.TextContent));
    }

    [Fact]
    public void List_shows_what_a_token_is_for()
    {
        Api.AddToken("Lesend", TimeSpan.FromDays(88), TokenAccess.AgentRead);
        Api.AddToken("Schreibend", TimeSpan.FromDays(88), TokenAccess.AgentWrite);
        Api.AddToken("Skript", TimeSpan.FromDays(88));

        Assert.Equal(
            [
                "KI-Agent, nur lesen, Snippets, läuft in 88 Tagen ab",
                "KI-Agent, lesen und schreiben, Snippets, läuft in 88 Tagen ab",
                "Snippets, läuft in 88 Tagen ab",
            ],
            Open().FindAll(".zeile .nebentext").Select(n => n.TextContent));
    }

    [Fact]
    public void Script_or_app_is_the_default()
    {
        var page = Open();

        Assert.False(HasChoice(page, "Nur lesen"));
        Create(page, "Laptop");

        page.WaitForAssertion(() => Assert.Contains(
            """POST /api/tokens {"name":"Laptop","modules":["snippets"],"expiresInDays":90,"access":"api"}""", Api.Requests));
        Assert.DoesNotContain("8081", page.Find(".neues-token").TextContent);
    }

    [Theory]
    [InlineData(false, "agentRead")]
    [InlineData(true, "agentWrite")]
    public void Agent_token_is_read_only_by_default(bool write, string access)
    {
        var page = Open();

        Choice(page, "KI-Agent").Change("on");
        Assert.Contains("Was ein Agent liest, geht an seinen KI-Anbieter.", page.Markup);
        if (write)
            Choice(page, "Lesen und schreiben").Change("on");
        Create(page, "Claude Code");

        page.WaitForAssertion(() => Assert.Contains(
            $$"""POST /api/tokens {"name":"Claude Code","modules":["snippets"],"expiresInDays":90,"access":"{{access}}"}""",
            Api.Requests));
        Assert.StartsWith("KI-Agent, ", page.Find(".zeile .nebentext").TextContent);
    }

    [Fact]
    public void All_active_modules_can_be_chosen()
    {
        Api.OtherModules.Add(new ModuleInfo("links", true));
        Api.OtherModules.Add(new ModuleInfo("kaputt", false));
        var page = Open();
        Assert.False(HasChoice(page, "kaputt"));

        Choice(page, "Snippets").Change(false);
        Create(page, "x");
        Assert.Equal("Bitte mindestens ein Modul wählen.", page.Find("[role=alert]").TextContent);
        Assert.DoesNotContain(Api.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));

        Choice(page, "links").Change(true);
        Choice(page, "Snippets").Change(true);
        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Contains(Api.Requests, r => r.Contains(""" "modules":["snippets","links"]""".Trim())));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Only_active_module_is_chosen_already()
    {
        Api.Module = new ModuleInfo("snippets", false);
        Api.OtherModules.Add(new ModuleInfo("links", true));
        var page = Open();

        Create(page, "x");

        page.WaitForAssertion(() => Assert.Contains(Api.Requests, r => r.Contains(""" "modules":["links"]""".Trim())));
    }

    [Theory]
    [InlineData(true, "http://<Adresse der Toolbox im Heimnetz>:9000/api/snippets/mcp")]
    [InlineData(false, "MCP ist ausgeschaltet. Erlaubte Adressen stehen in Mcp__AllowedNetworks.")]
    public void Agent_token_shows_where_to_connect(bool enabled, string expected)
    {
        Api.Mcp = new McpInfo(enabled, 9000);
        var page = Open();

        Choice(page, "KI-Agent").Change("on");
        Create(page, "Claude Code");

        page.WaitForAssertion(() => Assert.Contains(expected, page.Find(".neues-token").TextContent));
        // Eine spätere Auswahl gilt erst für das nächste Token.
        Choice(page, "Skript oder App").Change("on");
        Assert.Contains(expected, page.Find(".neues-token").TextContent);
    }

    private static IElement Choice(IRenderedComponent<Tokens> page, string label)
        => page.FindAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!;

    private static bool HasChoice(IRenderedComponent<Tokens> page, string label)
        => page.FindAll("label").Any(l => l.TextContent.Trim() == label);

    [Fact]
    public void Name_does_not_reorder_the_text_around_it()
    {
        const string name = "Mac\u202E<b>kooB</b>";
        Api.AddToken(name, TimeSpan.FromDays(88));

        var page = Open();

        Assert.Equal(name, page.Find(".zeile strong > bdi").TextContent);
        Assert.Empty(page.FindAll(".zeile b"));
    }

    [Fact]
    public void No_tokens_yet()
    {
        Assert.Contains("Noch keine Tokens.", Open().Markup);
    }

    [Fact]
    public async Task New_token_is_shown_exactly_once()
    {
        Api.AddToken("Alt", TimeSpan.FromDays(12));
        var page = Open();

        page.Find("select").Change("30");
        Create(page, "Laptop");

        page.WaitForAssertion(() => Assert.Equal(FakeApi.Secret, page.Find(".neues-token code").TextContent));
        Assert.Contains("Jetzt kopieren, das Token wird nur einmal angezeigt.", page.Markup);
        Assert.Contains(
            """POST /api/tokens {"name":"Laptop","modules":["snippets"],"expiresInDays":30,"access":"api"}""", Api.Requests);
        Assert.Equal(["Laptop", "Alt"], page.FindAll(".zeile strong").Select(n => n.TextContent));
        Assert.Equal("Snippets, gerade erstellt", page.Find(".zeile .nebentext").TextContent);
        Assert.Equal("", page.Find("input").GetAttribute("value"));

        await DisposeComponentsAsync();
        Assert.DoesNotContain(FakeApi.Secret, Open().Markup);
    }

    /// <summary>Sonst gäbe es zwei Zeilen mit derselben Kennung, und das Token erschiene nie.</summary>
    [Fact]
    public void New_token_is_shown_even_if_the_list_already_has_it()
    {
        var (load, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        Api.Delay = line => line == "GET /api/tokens" ? load.Task
            : line.StartsWith("POST", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = Render<Tokens>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        Create(page, "Laptop");
        page.WaitForAssertion(() => Assert.Single(Api.Tokens));
        load.SetResult();
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".zeile")));
        answer.SetResult();

        page.WaitForAssertion(() => Assert.Equal(FakeApi.Secret, page.Find(".neues-token code").TextContent));
        Assert.Single(page.FindAll(".zeile"));
    }

    [Fact]
    public async Task New_token_can_be_copied()
    {
        var copy = JSInterop.SetupVoid("toolbox.copy", _ => true);
        var page = Open();
        Create(page, "Laptop");
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Kopieren")));

        Button(page, "Kopieren").Click();

        var source = ((DotNetObjectReference<ClipboardSource>)copy.Invocations.Single().Arguments[0]!).Value;
        Assert.Equal(FakeApi.Secret, await source.ReadAsync());
    }

    [Fact]
    public void Rejected_token_shows_the_reason_and_keeps_the_name()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Erlaubt sind höchstens 100 Zeichen.");
        var page = Open();

        Create(page, "zu lang");

        page.WaitForAssertion(() => Assert.Equal(
            "Erlaubt sind höchstens 100 Zeichen.", page.Find("[role=alert]").TextContent));
        Assert.Equal("zu lang", page.Find("input").GetAttribute("value"));
        Assert.Empty(page.FindAll("code"));
    }

    [Fact]
    public void Revoking_asks_first()
    {
        Api.AddToken("MacBook", TimeSpan.FromDays(88));
        Api.AddToken("Backup", TimeSpan.FromDays(12));
        var page = Open();

        Button(page.FindAll(".zeile")[0], "Widerrufen").Click();
        Assert.Contains("Wirklich widerrufen?", page.Markup);
        Button(page, "Abbrechen").Click();
        Assert.Equal(2, Api.Tokens.Count);

        Button(page.FindAll(".zeile")[0], "Widerrufen").Click();
        Button(page.FindAll(".zeile")[0], "Widerrufen").Click();

        page.WaitForAssertion(() => Assert.Equal("Backup", Assert.Single(page.FindAll(".zeile strong")).TextContent));
        Assert.Equal("Backup", Assert.Single(Api.Tokens).Name);
    }

    [Fact]
    public void Revoking_the_new_token_hides_it()
    {
        var page = Open();
        Create(page, "Laptop");
        page.WaitForAssertion(() => Assert.Single(page.FindAll("code")));

        Button(page, "Widerrufen").Click();
        Button(page, "Widerrufen").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("code")));
    }

    [Fact]
    public void Failed_revoking_keeps_the_row_with_the_reason()
    {
        Api.AddToken("MacBook", TimeSpan.FromDays(88));
        Api.WriteError = (HttpStatusCode.ServiceUnavailable, "Gerade nicht.");
        var page = Open();

        Button(page, "Widerrufen").Click();
        Button(page, "Widerrufen").Click();

        page.WaitForAssertion(() => Assert.Equal("Gerade nicht.", page.Find(".zeile [role=alert]").TextContent));
    }

    [Fact]
    public void Inactive_module_is_a_hint_but_tokens_can_be_revoked()
    {
        Api.AddToken("MacBook", TimeSpan.FromDays(88));
        Api.Module = new ModuleInfo("snippets", false);

        var page = Open();

        Assert.Contains("Kein Modul ist aktiv.", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll("form, [role=alert]"));
        Assert.True(HasButton(page, "Widerrufen"));
    }

    [Fact]
    public async Task Ended_session_leads_back_here_and_keeps_the_draft()
    {
        await Services.GetRequiredService<Session>().RestoreDraftAsync();
        Services.GetRequiredService<Session>().Draft = "halb getippt";
        Services.GetRequiredService<NavigationManager>().NavigateTo("tokens");
        Api.SessionEnded = true;

        var page = Render<Tokens>();

        page.WaitForAssertion(() => Assert.Equal("http://localhost/login?returnUrl=%2Ftokens", Address));
        Assert.Equal(1, Calls("sessionStorage.setItem"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Clocks_may_differ(int serverAheadSeconds)
    {
        Api.ClockOffset = TimeSpan.FromSeconds(serverAheadSeconds);
        Api.AddToken("MacBook", TimeSpan.FromDays(90));

        Assert.Equal("Snippets, läuft in 90 Tagen ab", Open().Find(".zeile .nebentext").TextContent);
    }

    [Fact]
    public void Older_answer_never_replaces_a_newer_one()
    {
        var slow = new TaskCompletionSource();
        Api.Delay = request => request == "GET /api/tokens" ? slow.Task : Task.CompletedTask;
        var page = Render<Tokens>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/tokens", Api.Requests));
        Api.Delay = _ => Task.CompletedTask;
        Create(page, "Laptop");
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".zeile")));

        slow.SetResult();

        page.WaitForState(() => true);
        Assert.Single(page.FindAll(".zeile"));
    }

    [Fact]
    public void Results_are_announced_without_the_token()
    {
        var said = Announcements();
        var page = Open();

        Create(page, "Laptop");
        page.WaitForAssertion(() => Assert.Equal(
            ["Token erstellt. Jetzt kopieren, es wird nur einmal angezeigt."], said));
        Button(page, "Widerrufen").Click();
        Button(page, "Widerrufen").Click();
        page.WaitForAssertion(() => Assert.Equal("Token widerrufen", said[^1]));
    }

    [Fact]
    public void Buttons_say_which_token_they_belong_to()
    {
        Api.AddToken("MacBook", TimeSpan.FromDays(88));
        var page = Open();
        Button(page, "Widerrufen").Click();

        var buttons = page.FindAll(".zeile button");
        Assert.Equal(2, buttons.Count);
        Assert.All(buttons, b => Assert.Equal(
            "MacBook", page.Find("#" + b.GetAttribute("aria-describedby")).TextContent));
    }
}
