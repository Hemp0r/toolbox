using System.Net;
using Bunit;
using Bunit.JSInterop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Components;

namespace Toolbox.Web.Tests;

/// <summary>Der Rahmen um die Webseite eines Moduls. Was darin passiert, prüfen die Tests im Browser.</summary>
public sealed class ModuleFrameTests : WebTest
{
    private const string Evil = "<script>a</script>\u202Eb";
    private readonly BunitJSModuleInterop _script;
    private readonly BunitJSModuleInterop _channel;

    public ModuleFrameTests()
    {
        _script = JSInterop.SetupModule("./frame.js");
        _channel = _script.SetupModule("attach", _ => true);
        foreach (var function in new[] { "show", "run", "close" })
            _channel.SetupVoid(function, _ => true).SetVoidResult();
        foreach (var function in new[] { "showDialog", "closeDialog", "clearDrafts" })
            _script.SetupVoid(function, _ => true).SetVoidResult();
        Offer("probe", "Probe");
    }

    private void Offer(string id, string name, string version = "1.0.0")
    {
        Api.OtherModules.RemoveAll(m => m.Id == id);
        Api.OtherModules.Add(new(id, true, Name: name, HasPage: true, Version: version));
        Api.ModulePages[id] = new(name, version, $"/m-files/{Guid.NewGuid():n}/index.html", Api.User.Id, "anna", ["editor"]);
    }

    /// <summary>Wie im Layout: Die Seite sagt, welches Modul offen ist, gezeichnet wird es daneben.</summary>
    private sealed class Layout : ComponentBase
    {
        [Parameter]
        public required string Id { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<Pages.ModulePage>(0);
            builder.AddComponentParameter(1, nameof(Pages.ModulePage.Id), Id);
            builder.CloseComponent();
            builder.OpenComponent<FrameHost>(2);
            builder.CloseComponent();
        }
    }

    private IRenderedComponent<Layout> Open(string address = "m/probe")
    {
        GoTo(address);
        return Render<Layout>(parameters => parameters.Add(p => p.Id, address.Split('/', '?')[1]));
    }

    /// <summary>Der Tab ist wieder zu sehen.</summary>
    private static Task ReturnToTabAsync(IRenderedComponent<Layout> page)
        => page.InvokeAsync(page.FindComponent<Pages.ModulePage>().Instance.ReloadAsync);

    private IRenderedComponent<ModuleFrame> OpenFrame(string address = "m/probe")
        => Open(address).WaitForComponent<ModuleFrame>();

    [Fact]
    public void Frame_is_locked_and_named()
    {
        var frame = OpenFrame("m/probe/berlin/heute?tag=2#x");

        var iframe = frame.Find("iframe");
        Assert.Equal("Probe", iframe.GetAttribute("title"));
        Assert.Equal("allow-scripts allow-downloads allow-forms", iframe.GetAttribute("sandbox"));
        Assert.Equal("clipboard-write", iframe.GetAttribute("allow"));
        // Die Adresse setzt erst das Skript, wenn es zuhört.
        Assert.Null(iframe.GetAttribute("src"));
        var target = Assert.IsType<FrameTarget>(Assert.Single(_script.Invocations["attach"]).Arguments[2]);
        Assert.Equal(
            ("probe", "1.0.0", Api.ModulePages["probe"].Url, Api.User.Id, "anna", "berlin/heute?tag=2"),
            (target.Id, target.Version, target.Url, target.UserId, target.UserName, target.Path));
        Assert.Equal(["editor"], target.Roles);
        // Sonst holte Blazor bei jedem Wechsel den Fokus aus dem iframe.
        Assert.Empty(frame.FindAll("h1"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void Unknown_module_shows_the_hint(HttpStatusCode status)
    {
        Api.NoPage = status;

        var page = Open("m/fehlt");

        page.WaitForAssertion(() => Assert.Contains("Das Modul „fehlt“ ist nicht verfügbar.", page.Find(".hinweis").TextContent));
        Assert.Equal("Fehlt", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll("iframe"));
    }

    [Fact]
    public void Broken_module_says_why()
    {
        Api.ModulePages.Clear();
        Api.OtherModules.Clear();
        Api.OtherModules.Add(new("probe", false, "Die Daten sind neuer.", "Probe", false, "1.0.0"));

        var page = Open();

        page.WaitForAssertion(() => Assert.Contains("Die Daten sind neuer.", page.Find(".hinweis").TextContent));
        Assert.Contains("Das Modul „Probe“ ist nicht aktiv.", page.Find(".hinweis").TextContent);
    }

    [Fact]
    public void Failure_can_be_tried_again()
    {
        var good = Api.ModulePages["probe"];
        Api.ModulePages.Clear();
        Api.NoPage = HttpStatusCode.InternalServerError;
        var page = Open();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[role=alert]")));

        Api.ModulePages["probe"] = good;
        Button(page, "Noch einmal versuchen").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("iframe")));
    }

    [Fact]
    public void Subpage_keeps_the_frame()
    {
        var page = Open("m/probe/a");
        var frame = page.WaitForComponent<ModuleFrame>().Instance;

        GoTo("m/probe/b?c=d");

        page.WaitForAssertion(() => Assert.Equal("b?c=d", _channel.VerifyInvoke("show").Arguments[0]));
        // Eine Abfrage allein ändert für den Router nichts an der Seite.
        GoTo("m/probe/b?c=e");
        page.WaitForAssertion(() => Assert.Equal("b?c=e", _channel.Invocations["show"][^1].Arguments[0]));
        Assert.Same(frame, page.FindComponent<ModuleFrame>().Instance);
        Assert.Single(_script.Invocations["attach"]);
    }

    [Fact]
    public void Another_module_gets_a_new_frame()
    {
        Offer("zwei", "Zwei");
        var page = Open();
        page.WaitForAssertion(() => Assert.Single(_script.Invocations["attach"]));

        GoTo("m/zwei");
        page.Render(parameters => parameters.Add(p => p.Id, "zwei"));

        page.WaitForAssertion(() => Assert.Equal("Zwei", page.Find("iframe").GetAttribute("title")));
        page.WaitForAssertion(() => _channel.VerifyInvoke("close"));
        Assert.Equal(2, _script.Invocations["attach"].Count);
    }

    [Fact]
    public async Task Update_offers_to_reload_but_does_not()
    {
        var page = Open();
        var frame = page.WaitForComponent<ModuleFrame>();
        await page.InvokeAsync(Services.GetRequiredService<Rights>().LoadAsync);
        Assert.Empty(page.FindAll(".hinweis"));

        Offer("probe", "Probe", "1.1.0");
        await ReturnToTabAsync(page);

        page.WaitForAssertion(() => Assert.Contains("Dieses Modul wurde aktualisiert.", page.Find(".hinweis").TextContent));
        Assert.Same(frame.Instance, page.FindComponent<ModuleFrame>().Instance);
        Assert.Single(_script.Invocations["attach"]);

        Button(page, "Neu laden").Click();
        page.WaitForAssertion(() => Assert.Equal(2, _script.Invocations["attach"].Count));
        Assert.Empty(page.FindAll(".hinweis"));
    }

    [Fact]
    public async Task Module_taken_away_shows_the_hint()
    {
        var page = Open();
        page.WaitForComponent<ModuleFrame>();

        Api.OtherModules.RemoveAll(m => m.Id == "probe");
        Api.ModulePages.Clear();
        await ReturnToTabAsync(page);

        page.WaitForAssertion(() => Assert.Contains("ist nicht verfügbar", page.Find(".hinweis").TextContent));
        Assert.Empty(page.FindAll("iframe"));
    }

    [Fact]
    public async Task Names_are_shown_as_text()
    {
        Offer("probe", Evil);
        var frame = OpenFrame();
        await frame.InvokeAsync(() => frame.Instance.ShowActions([new("a", Evil)]));

        Assert.Equal(Evil, frame.Find("iframe").GetAttribute("title"));
        Assert.Equal(Evil, frame.Find("button bdi").TextContent);
        Assert.Empty(frame.FindAll("script"));
    }

    [Fact]
    public async Task Action_is_locked_until_it_is_done()
    {
        var run = _channel.SetupVoid("run", "a");
        var frame = OpenFrame();
        await frame.InvokeAsync(() => frame.Instance.ShowActions([new("a", "Speichern"), new("b", "Neu")]));

        Button(frame, "Speichern").Click();
        frame.WaitForAssertion(() => Assert.True(Button(frame, "Speichern").HasAttribute("disabled")));
        Assert.False(Button(frame, "Neu").HasAttribute("disabled"));

        run.SetVoidResult();
        frame.WaitForAssertion(() => Assert.False(Button(frame, "Speichern").HasAttribute("disabled")));
        await frame.InvokeAsync(() => frame.Instance.ShowActions([]));
        Assert.Empty(frame.FindAll("button"));
    }

    [Fact]
    public async Task Link_is_shown_as_text_and_closing_means_no()
    {
        var frame = OpenFrame();
        var answer = frame.InvokeAsync(() => frame.Instance.OpenLinkAsync("https://example.com/\u202Efdp.exe"));

        frame.WaitForAssertion(() => _script.VerifyInvoke("showDialog"));
        Assert.Equal("https://example.com/\u202Efdp.exe", frame.Find("dialog .umbrechen bdi").TextContent);
        var link = frame.Find("dialog a");
        Assert.Equal(("_blank", "noopener noreferrer"), (link.GetAttribute("target"), link.GetAttribute("rel")));
        Assert.False(answer.IsCompleted);

        // Das meldet der Browser auch nach Escape. Den Fokus gibt er dabei selbst zurück.
        await frame.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);
        Assert.False(await answer);
        Assert.Empty(frame.FindAll("dialog"));
    }

    [Fact]
    public async Task Opened_link_means_yes()
    {
        var frame = OpenFrame();
        var answer = frame.InvokeAsync(() => frame.Instance.OpenLinkAsync("https://example.com/"));
        frame.WaitForAssertion(() => Assert.NotEmpty(frame.FindAll("dialog a")));

        frame.Find("dialog a").Click();
        _script.VerifyInvoke("closeDialog");
        await frame.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);

        Assert.True(await answer);
    }

    [Fact]
    public async Task Leaving_answers_an_open_question()
    {
        var page = Open();
        var frame = page.WaitForComponent<ModuleFrame>();
        var answer = frame.InvokeAsync(() => frame.Instance.OpenLinkAsync("https://example.com/"));

        Offer("zwei", "Zwei");
        GoTo("m/zwei");
        page.Render(parameters => parameters.Add(p => p.Id, "zwei"));

        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Drafts_that_cannot_be_kept_stop_the_login()
    {
        _script.Setup<bool>("holdDrafts").SetResult(false);
        var frame = OpenFrame();
        var before = Address;

        var message = await frame.InvokeAsync(frame.Instance.SignInAsync);

        Assert.Contains("nicht behalten", message);
        Assert.Equal(before, Address);
    }

    [Fact]
    public async Task Expired_session_returns_to_the_subpage()
    {
        _script.Setup<bool>("holdDrafts").SetResult(true);
        var frame = OpenFrame("m/probe/berlin?tag=2");

        Assert.Null(await frame.InvokeAsync(frame.Instance.SignInAsync));

        Assert.EndsWith("/login?returnUrl=%2Fm%2Fprobe%2Fberlin%3Ftag%3D2", Address);
    }

    [Fact]
    public async Task Signing_out_forgets_the_drafts()
    {
        OpenFrame();

        await Services.GetRequiredService<ModuleFrames>().ClearAsync();

        _script.VerifyInvoke("clearDrafts");
        JSInterop.VerifyInvoke("sessionStorage.removeItem");
    }

    /// <summary>Vier arbeiten, und der Nutzer geht zu der zurück, die am längsten unsichtbar ist.</summary>
    [Fact]
    public async Task Returning_to_the_oldest_page_finds_it_as_it_was()
    {
        _channel.SetupVoid("hide").SetVoidResult();
        var frames = Services.GetRequiredService<OpenFrames>();
        var said = Announcements();
        var page = Open();
        foreach (var id in new[] { "zwei", "drei", "vier", "probe" })
        {
            Offer(id, id);
            await page.InvokeAsync(() => frames.SetBusy(frames.All.Single(frame => frame.Visible).Id, true));
            GoTo($"m/{id}");
            page.Render(parameters => parameters.Add(p => p.Id, id));
            page.WaitForAssertion(() => Assert.True(frames.Find(id)?.Visible));
        }

        Assert.Equal(["probe", "zwei", "drei", "vier"], frames.All.Select(frame => frame.Id));
        Assert.Equal(4, page.FindComponents<ModuleFrame>().Count);
        Assert.Empty(said);
    }

    [Fact]
    public async Task Page_that_grabbed_the_keyboard_is_closed()
    {
        var frame = OpenFrame();

        await frame.InvokeAsync(frame.Instance.Grabbed);

        Assert.StartsWith("„Probe“ wollte im Hintergrund", Assert.Single(Services.GetRequiredService<OpenFrames>().Notices).Text);
    }
}
