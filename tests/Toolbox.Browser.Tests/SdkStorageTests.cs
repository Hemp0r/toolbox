using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Einstellungen und Entwürfe gehören genau einem Modul und einem Nutzer.</summary>
public sealed class SdkStorageTests(Browsers browsers) : BrowserTest(browsers)
{
    private static Task<string> DraftAsync(IFrame frame) => frame.EvaluateAsync<string>("sdk.draft.get()");

    [Theory, InBoth]
    public async Task Settings_belong_to_module_and_user(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("Promise.all([sdk.storage.set('ort', { name: 'Berlin' }), sdk.storage.set('__proto__', 'x'), sdk.storage.set('weg', 1)])");
        await frame.EvaluateAsync("sdk.storage.remove('weg')");

        await page.ReloadAsync();
        frame = await ModuleAsync(page);
        const string all = "async () => JSON.stringify([await sdk.storage.get('ort') ?? null, await sdk.storage.get('__proto__') ?? null, await sdk.storage.get('weg') ?? null])";
        Assert.Equal("[{\"name\":\"Berlin\"},\"x\",null]", await frame.EvaluateAsync<string>(all));

        Assert.Equal("[null,null,null]", await (await SwitchAsync(page, "Andere")).EvaluateAsync<string>(all));

        EndSession();
        await SignInAsync("ben");
        await page.GotoAsync("/m/probe");
        Assert.Equal("[null,null,null]", await (await ModuleAsync(page)).EvaluateAsync<string>(all));
    }

    [Theory, InBoth]
    public async Task Settings_over_64_KB_are_refused(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.Equal("ok", await ErrorAsync(frame, "sdk.storage.set('a', 'x'.repeat(40_000))"));
        Assert.StartsWith("413 ", await ErrorAsync(frame, "sdk.storage.set('b', 'x'.repeat(30_000))"));
        // Umlaute zählen doppelt.
        Assert.StartsWith("413 ", await ErrorAsync(frame, "sdk.storage.set('a', 'ä'.repeat(40_000))"));
        Assert.Equal(40_000, await frame.EvaluateAsync<int>("sdk.storage.get('a').then(a => a.length)"));
    }

    [Theory, InBoth]
    public async Task Draft_survives_a_page_change_and_a_new_login(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("sdk.draft.set('Größe')");

        frame = await SwitchAsync(page, "Andere");
        Assert.Equal("", await DraftAsync(frame));
        await frame.EvaluateAsync("sdk.draft.set('anderer')");
        frame = await SwitchAsync(page, "Probe");
        Assert.Equal("Größe", await DraftAsync(frame));

        await ExpireAsync(page, frame);
        frame = await ModuleAsync(page);
        Assert.Equal("Größe", await DraftAsync(frame));
        Assert.Equal("anderer", await DraftAsync(await SwitchAsync(page, "Andere")));
        Assert.StartsWith("413 ", await ErrorAsync(frame = await SwitchAsync(page, "Probe"), "sdk.draft.set('x'.repeat(1024 * 1024 + 1))"));
        Assert.Equal("Größe", await DraftAsync(frame));
    }

    [Theory, InBoth]
    public async Task Draft_is_gone_after_logout(string browser)
    {
        var page = await OpenAsync(browser);
        await (await ModuleAsync(page)).EvaluateAsync("sdk.draft.set('Geheim')");

        await page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Abgemeldet" }).WaitForAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Neu anmelden" }).ClickAsync();

        Assert.Equal("", await DraftAsync(await SwitchAsync(page, "Probe")));
    }

    [Theory, InBoth]
    public async Task Draft_of_another_user_is_not_shown(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("sdk.draft.set('Von Anna')");
        (Toolbox.Authelia.Subject, Toolbox.Authelia.Username) = ("sub-ben", "ben");

        await ExpireAsync(page, frame);

        frame = await ModuleAsync(page);
        Assert.Equal("ben", await frame.EvaluateAsync<string>("sdk.user.then(u => u.name)"));
        Assert.Equal("", await DraftAsync(frame));
        // Auch die nächste Anmeldung schleppt ihn nicht weiter mit.
        Assert.DoesNotContain("Anna", await page.EvaluateAsync<string>(
            "async () => { (await import('/frame.js')).holdDrafts(); return JSON.stringify(sessionStorage); }"));
    }

    [Theory, InBoth]
    public async Task Another_user_in_an_open_tab_gets_nothing_of_the_first(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("sdk.draft.set('Von Anna').then(() => sdk.storage.set('ort', 'Kiel'))");

        // In einem anderen Fenster, dieses hier merkt davon noch nichts.
        await SignInAsync("ben");
        foreach (var call in new[] { "get('ping')", "post('notes', 'Von Anna')", "upload('notes', 'Von Anna')", "stream('stream')" })
            Assert.StartsWith("409 ", await ErrorAsync(frame, $"sdk.api.{call}"));

        await page.EvaluateAsync("() => { document.dispatchEvent(new Event('visibilitychange')); }");
        await EventuallyAsync(() => page.Frames.All(f => f != frame), "Die Seite von Anna steht noch da.");
        frame = await ModuleAsync(page);
        Assert.Equal("ben", await frame.EvaluateAsync<string>("sdk.user.then(u => u.name)"));
        Assert.Equal("", await DraftAsync(frame));
        Assert.Equal("nichts", await frame.EvaluateAsync<string>("sdk.storage.get('ort').then(ort => ort ?? 'nichts')"));
        Assert.Equal("[]", await frame.EvaluateAsync<string>("sdk.api.get('notes').then(a => a.text())"));
    }

    /// <summary>Die Sitzung läuft ab, der nächste Aufruf führt zur Anmeldung und zurück.</summary>
    private async Task ExpireAsync(IPage page, IFrame frame)
    {
        EndSession();
        var back = page.WaitForResponseAsync(r => r.Url.Contains("/signin-oidc", StringComparison.Ordinal));
        await frame.EvaluateAsync("() => { sdk.api.get('ping').catch(() => { }); }");
        await back;
        await page.WaitForURLAsync("**/m/probe");
        await page.WaitForLoadStateAsync();
    }
}
