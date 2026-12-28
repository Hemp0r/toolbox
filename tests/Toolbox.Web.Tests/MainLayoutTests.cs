using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Web.Layout;

namespace Toolbox.Web.Tests;

public sealed class MainLayoutTests : WebTest
{
    public MainLayoutTests() => Api.OtherModules.AddRange([new("dateien", true), new("bilder", true), new("dokumente", true)]);

    private IRenderedComponent<MainLayout> RenderLoaded()
    {
        var layout = Render<MainLayout>(parameters => parameters.Add(l => l.Body, "<p>Inhalt der Seite</p>"));
        layout.WaitForAssertion(() => Assert.True(Services.GetRequiredService<Rights>().Loaded));
        return layout;
    }

    [Fact]
    public void Unusable_modules_disappear_from_the_sidebar()
    {
        Api.OtherModules.RemoveAll(m => m.Id == "bilder");
        // Ein fehlerhaftes bleibt: seine Seite sagt, was los ist.
        Api.OtherModules[0] = new("dateien", false, "Kaputt.");

        var layout = RenderLoaded();

        layout.WaitForAssertion(() => Assert.DoesNotContain("Bilder", Links(layout, "Bereiche")));
        Assert.Subset(Links(layout, "Bereiche").ToHashSet(), new HashSet<string> { "Snippets", "Dateien", "Generatoren", "Tokens" });
    }

    [Fact]
    public void Modules_with_a_page_are_in_the_bar_by_name()
    {
        Api.OtherModules.AddRange(
            [new("a1", true, Name: "Wetter", HasPage: true, Version: "1.0"), new("b2", true, Name: "Äpfel", HasPage: true, Version: "1.0")]);
        GoTo("m/a1/berlin?tag=2");

        var layout = RenderLoaded();

        layout.WaitForAssertion(() => Assert.Equal(
            ["Snippets", "Dateien", "Bilder", "Dokumente", "Generatoren", "Äpfel", "Wetter", "Tokens"], Links(layout, "Bereiche")));
        Assert.Equal("m/a1", Link(layout, "Wetter").GetAttribute("href"));
        Assert.Equal("Wetter", Assert.Single(layout.FindAll("nav a.active")).TextContent);
        Assert.Equal("Wetter", layout.Find(".aktuell").TextContent);
    }

    [Fact]
    public void Module_without_a_page_is_not()
    {
        Api.OtherModules.Add(new("a1", true, Name: "Wetter", Version: "1.0"));

        var layout = RenderLoaded();

        Assert.DoesNotContain("Wetter", Links(layout, "Bereiche"));
    }

    [Fact]
    public async Task Bar_changes_after_an_installation()
    {
        var layout = RenderLoaded();
        Assert.DoesNotContain("Wetter", Links(layout, "Bereiche"));

        // Das tut die Seite "Module" nach jeder Änderung.
        Api.OtherModules.Add(new("a1", true, Name: "Wetter", HasPage: true, Version: "1.0"));
        await layout.InvokeAsync(Services.GetRequiredService<Rights>().LoadAsync);
        layout.WaitForAssertion(() => Assert.Contains("Wetter", Links(layout, "Bereiche")));

        Api.OtherModules.RemoveAll(m => m.Id == "a1");
        await layout.InvokeAsync(Services.GetRequiredService<Rights>().LoadAsync);
        layout.WaitForAssertion(() => Assert.DoesNotContain("Wetter", Links(layout, "Bereiche")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_admins_see_the_module_page_link(bool admin)
    {
        Api.User = Api.User with { Admin = admin };

        var layout = RenderLoaded();

        layout.WaitForAssertion(() => Assert.Equal(admin, Links(layout, "Bereiche").Contains("Module")));
    }

    [Theory]
    [InlineData(0, "Module")]
    [InlineData(1, "Module1, 1 Update")]
    [InlineData(12, "Module12, 12 Updates")]
    public void Number_of_updates_stands_at_the_module_page(int updates, string text)
    {
        Api.User = Api.User with { Admin = true, Updates = updates };
        var layout = RenderLoaded();
        Assert.Equal(text, string.Concat(layout.Find("nav a[href=module]").TextContent.Split('\n').Select(line => line.Trim())));
    }

    [Fact]
    public void Address_of_an_unusable_module_explains_itself()
    {
        Api.OtherModules.RemoveAll(m => m.Id == "bilder");
        GoTo("bilder/groesse");

        var layout = RenderLoaded();

        layout.WaitForAssertion(() => Assert.Contains(
            "Das Modul „bilder“ ist nicht verfügbar.", layout.Find("main .hinweis").TextContent));
        Assert.Contains("Es ist abgeschaltet oder für dich nicht freigegeben.", layout.Find("main .hinweis").TextContent);
        Assert.Equal("Bilder", layout.Find("main h1").TextContent);
        Assert.DoesNotContain("Inhalt der Seite", layout.Markup);
        Assert.Empty(Links(layout, "Werkzeuge"));
        Assert.EndsWith("/bilder/groesse", Address);
    }

    /// <summary>Gilt dann bis zum Neuladen.</summary>
    [Fact]
    public async Task Postponing_works_without_storage()
    {
        JSInterop.SetupVoid("sessionStorage.setItem", SetupKey, "1").SetException(new Microsoft.JSInterop.JSException("verboten"));
        var session = Services.GetRequiredService<Session>();

        await session.PostponeSetupAsync();

        Assert.True(await session.IsSetupPostponedAsync());
    }

    [Theory]
    [InlineData("bilder")]
    [InlineData("connect?port=1")]
    public void Other_addresses_never_lead_to_the_setup(string path)
    {
        Api.User = Api.User with { Setup = true };
        GoTo(path);

        RenderLoaded();

        Assert.EndsWith(path, Address);
    }

    [Fact]
    public async Task Later_is_forgotten_on_sign_out()
    {
        var session = Services.GetRequiredService<Session>();
        await session.PostponeSetupAsync();
        var layout = RenderLoaded();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Single(
            JSInterop.Invocations["sessionStorage.removeItem"], i => Equals(i.Arguments[0], SetupKey)));
        Assert.False(await session.IsSetupPostponedAsync());
    }

    [Fact]
    public void Failed_loading_hides_nothing()
    {
        Api.SessionEnded = true;

        var layout = Render<MainLayout>(parameters => parameters.Add(l => l.Body, "<p>Inhalt der Seite</p>"));

        layout.WaitForAssertion(() => Assert.NotNull(Services.GetRequiredService<Rights>().Error));
        Assert.Contains("Bilder", Links(layout, "Bereiche"));
        Assert.DoesNotContain("Module", Links(layout, "Bereiche"));
        Assert.Contains("Inhalt der Seite", layout.Markup);
        Assert.Equal("http://localhost/", Address);
    }

    [Fact]
    public void Rights_are_forgotten_on_sign_out()
    {
        Api.User = Api.User with { Admin = true };
        var layout = RenderLoaded();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Null(Services.GetRequiredService<Rights>().Me));
    }

    [Fact]
    public async Task Every_page_state_is_cleared_on_sign_out()
    {
        var (images, uploads) = await FillAsync();
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Empty(uploads.Items));
        Assert.Empty(images.Items);
    }

    /// <summary>Ein Modul, das im Hintergrund weiterarbeitet, bekommt 401, noch bevor das Abmelden fertig ist.</summary>
    [Fact]
    public async Task Signing_out_does_not_lead_back_to_the_login()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.Contains("logout", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var session = Services.GetRequiredService<Session>();
        var layout = RenderLoaded();
        var before = Address;

        Button(layout, "Abmelden").Click();
        Assert.Equal("Abgemeldet", await session.SignInAgainAsync());
        answer.SetResult();
        layout.WaitForAssertion(() => Assert.Equal("Abgemeldet", layout.Find("h1").TextContent));

        Assert.Equal("Abgemeldet", await session.SignInAgainAsync());
        Assert.Equal(before, Address);
    }

    [Fact]
    public async Task One_failing_state_does_not_keep_the_others()
    {
        Services.Insert(0, ServiceDescriptor.Scoped<IPageState, FailingState>());
        var (images, uploads) = await FillAsync();
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal("Abgemeldet", layout.Find("h1").TextContent));
        Assert.Empty(images.Items);
        Assert.Empty(uploads.Items);
    }

    [Fact]
    public async Task One_hanging_state_does_not_keep_the_others()
    {
        Services.Insert(0, ServiceDescriptor.Scoped<IPageState, HangingState>());
        var (images, uploads) = await FillAsync();
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Empty(uploads.Items));
        Assert.Empty(images.Items);
        Assert.Equal("Abgemeldet", layout.Find("h1").TextContent);
    }

    private sealed class HangingState : IPageState
    {
        public Task ClearAsync() => new TaskCompletionSource().Task;
    }

    private sealed class FailingState : IPageState
    {
        public Task ClearAsync() => throw new InvalidOperationException("Kaputt.");
    }

    private async Task<(ImageQueue Images, UploadQueue Uploads)> FillAsync()
    {
        JSInterop.Setup<PartResult>("toolbox.files.send", _ => true);
        var images = Services.GetRequiredService<ImageQueue>();
        await images.AddAsync([new PickedFile(1, "a.heic", 4_100_000)]);
        var uploads = Services.GetRequiredService<UploadQueue>();
        // Wartet auf die Antwort des Servers und läuft deshalb beim Abmelden noch.
        _ = uploads.AddAsync([new PickedFile(1, "a.zip", 1_000), new PickedFile(2, "b.zip", 1_000)]);
        Assert.Single(images.Items);
        Assert.Equal(2, uploads.Items.Count);
        return (images, uploads);
    }

    [Route("/bilder"), ToolPage("bilder", "Konvertieren")]
    private sealed class Convert;

    [Route("/bilder/groesse"), ToolPage("bilder", "Größe", 1)]
    private sealed class Resize;

    private static string[] Links(IRenderedComponent<MainLayout> layout, string nav)
        => [.. layout.FindAll($"nav[aria-label={nav}] a").Select(a => a.TextContent)];

    private static IElement Link(IRenderedComponent<MainLayout> layout, string title)
        => layout.FindAll("nav a").Single(a => a.TextContent == title);


    private string? _menuButton;

    /// <param name="calls">Einmal beim Öffnen, noch einmal beim Schließen.</param>
    private void AssertMenuButtonHasFocus(int calls)
        => Assert.Equal(_menuButton, Assert.IsType<ElementReference>(
            JSInterop.VerifyFocusAsyncInvoke(calls)[^1].Arguments[0]).Id);

    /// <summary>Safari gibt einem angeklickten Knopf keinen Fokus, dann käme Escape nicht im Menü an.</summary>
    [Fact]
    public void Opened_menu_has_the_focus()
    {
        OpenMenu();

        AssertMenuButtonHasFocus(1);
    }

    private IRenderedComponent<MainLayout> OpenMenu()
    {
        var layout = Render<MainLayout>();
        // Nach dem nächsten Zeichnen kennt bUnit die Kennung nicht mehr.
        _menuButton = Button(layout, "Menü").GetAttribute("blazor:elementReference");
        Assert.False(string.IsNullOrEmpty(_menuButton));
        Button(layout, "Menü").Click();
        Assert.True(HasButton(layout, "Schließen"));
        return layout;
    }

    [Fact]
    public void Sidebar_lists_the_areas()
    {
        GoTo("bilder/gibtsnicht");
        var layout = Render<MainLayout>();

        // Nur diese vier, damit neue Bereiche hier nichts ändern müssen.
        string[] first = ["Snippets", "Dateien", "Bilder", "Tokens"];
        layout.WaitForAssertion(() => Assert.Equal(first, Links(layout, "Bereiche").Intersect(first)));
        Assert.Equal("Bilder", layout.Find("a.active").TextContent);
        // Am Handy sind die Links meist zu, dann sagt es nur die Kopfzeile.
        Assert.Equal("Bilder", layout.Find(".aktuell").TextContent);
    }

    [Fact]
    public void Menu_button_opens_and_closes()
    {
        var layout = Render<MainLayout>();
        Assert.Equal("false", Button(layout, "Menü").GetAttribute("aria-expanded"));
        Assert.Equal(layout.Find("nav").Id, Button(layout, "Menü").GetAttribute("aria-controls"));

        Button(layout, "Menü").Click();
        Assert.Equal("true", Button(layout, "Schließen").GetAttribute("aria-expanded"));

        Button(layout, "Schließen").Click();
        Assert.Equal("false", Button(layout, "Menü").GetAttribute("aria-expanded"));
    }

    [Theory]
    [InlineData("Generatoren")]
    [InlineData("Dateien")]
    [InlineData("Tokens")]
    public void Menu_closes_after_choosing_even_the_current_area(string area)
    {
        var layout = OpenMenu();

        Link(layout, area).Click();

        Assert.True(HasButton(layout, "Menü"));
        // Der angeklickte Link ist jetzt unsichtbar. Beim offenen Bereich setzt auch der Router keinen neuen Fokus.
        AssertMenuButtonHasFocus(2);
    }

    [Fact]
    public void Menu_closes_when_the_page_changes_otherwise()
    {
        var layout = OpenMenu();

        // Wie der Router bei "Zurück" im Browser.
        layout.Render(parameters => parameters.Add(l => l.Body, "<h1>Dateien</h1>"));

        Assert.True(HasButton(layout, "Menü"));
    }

    /// <summary>Auf einer langsamen Leitung ist der Knopf lange vor den Rechten da.</summary>
    [Fact]
    public async Task Menu_opened_while_loading_stays_open()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = _ => answer.Task;
        var layout = OpenMenu();
        var rights = Services.GetRequiredService<Rights>();
        Assert.False(rights.Loaded);

        answer.SetResult();
        layout.WaitForAssertion(() => Assert.True(rights.Loaded));
        // Was das Laden noch nach sich zieht, ist danach auch gezeichnet.
        await layout.InvokeAsync(() => { });

        Assert.True(HasButton(layout, "Schließen"));
    }

    [Fact]
    public void Escape_closes_the_menu_and_focuses_the_button()
    {
        var layout = OpenMenu();

        Link(layout, "Dateien").KeyDown(Key.Tab);
        Assert.True(HasButton(layout, "Schließen"));
        Link(layout, "Dateien").KeyDown(Key.Escape);

        Assert.True(HasButton(layout, "Menü"));
        AssertMenuButtonHasFocus(2);
    }

    [Fact]
    public void Escape_without_an_open_menu_leaves_the_focus()
    {
        var layout = Render<MainLayout>();

        Link(layout, "Dateien").KeyDown(Key.Escape);

        JSInterop.VerifyNotInvoke("Blazor._internal.domWrapper.focus");
    }

    [Fact]
    public void Signed_out_shows_no_areas()
    {
        var layout = OpenMenu();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal("Abgemeldet", layout.Find("h1").TextContent));
        Assert.Empty(layout.FindAll("header a, header button, nav"));
    }

    [Fact]
    public void Tabs_show_for_areas_with_several_pages()
    {
        Services.AddSingleton(new Navigation([typeof(Convert), typeof(Resize)]));
        GoTo("bilder/groesse?a=b");

        var layout = Render<MainLayout>();

        Assert.Equal(["Konvertieren", "Größe"], Links(layout, "Werkzeuge"));
        Assert.Equal(
            "Größe", Assert.Single(layout.FindAll("nav[aria-label=Werkzeuge] a[aria-current=page]")).TextContent);
        Assert.Equal("bilder/groesse", Link(layout, "Größe").GetAttribute("href"));
    }

    [Fact]
    public void Tabs_follow_the_address()
    {
        Services.AddSingleton(new Navigation([typeof(Convert), typeof(Resize)]));
        var layout = Render<MainLayout>();
        Assert.Empty(Links(layout, "Werkzeuge"));

        GoTo("bilder");
        layout.Render(parameters => parameters.Add(l => l.Body, "<h1>Bilder</h1>"));

        Assert.Equal(["Konvertieren", "Größe"], Links(layout, "Werkzeuge"));
    }

    [Fact]
    public void One_hidden_element_announces_results_even_repeated_ones()
    {
        var session = Services.GetRequiredService<Session>();
        var layout = Render<MainLayout>();
        Assert.Equal("", layout.Find("[role=status]").TextContent);

        session.Announce("Kopiert");
        layout.WaitForAssertion(() => Assert.Equal("Kopiert", layout.Find("[role=status]").TextContent));
        var renders = layout.RenderCount;
        session.Announce("Kopiert");

        // Vorleser melden nur Änderungen, deshalb muss auch dieselbe Meldung ein neues Element sein.
        layout.WaitForAssertion(() => Assert.True(layout.RenderCount > renders));
        Assert.Equal("Kopiert", layout.Find("[role=status]").TextContent);
    }

    /// <summary>Ein Upload bricht ab: Das darf nicht nur ein Vorleser sagen.</summary>
    [Fact]
    public void Closed_module_is_visible_until_dismissed()
    {
        var channel = JSInterop.SetupModule("./frame.js").SetupModule("attach", _ => true);
        channel.SetupVoid("close").SetVoidResult();
        var frames = Services.GetRequiredService<OpenFrames>();
        var layout = RenderLoaded();
        Assert.Empty(layout.FindAll("main .hinweis"));
        foreach (var name in new[] { "A", "B" })
            layout.InvokeAsync(() => frames.Show(name, new(name, "1.0.0", "/m-files/x/index.html", Api.User.Id, "anna", []), ""));
        // Ohne Arbeit ging "A" beim Wechsel still zu.
        Assert.Empty(layout.FindAll("main .hinweis"));

        layout.InvokeAsync(() => frames.CloseForGrabbing("B"));

        layout.WaitForAssertion(() => Assert.StartsWith("„B“ wollte im Hintergrund", layout.Find("main .hinweis span").TextContent));
        Assert.Equal(layout.Find("main .hinweis span").TextContent, layout.Find("[role=status]").TextContent);
        Assert.Contains("Inhalt der Seite", layout.Markup);
        // Vorgelesen wird es schon oben.
        Assert.Null(layout.Find("main .hinweis").GetAttribute("role"));

        Button(layout, "Schließen").Click();

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("main .hinweis")));
        JSInterop.VerifyFocusAsyncInvoke();
    }
}
