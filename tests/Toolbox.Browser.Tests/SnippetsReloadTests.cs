using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Kommt der Nutzer zum Tab zurück, holt die Seite still nach, was andere Geräte inzwischen geschickt haben.</summary>
public sealed class SnippetsReloadTests(Browsers browsers) : SnippetsTest(browsers)
{
    private static Row[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => new Row($"Text {i}", AgeMinutes: i + 1))];

    [Theory, InBoth]
    public async Task Coming_back_disturbs_nothing(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, Many(120));
        await Button(frame, "Mehr laden").ClickAsync();
        await Field(frame).FillAsync("Entwurf");
        await ExpandAsync(frame, 60);
        var title = frame.GetByLabel("Titel").Locator("visible=true");
        await title.FillAsync("halber Tit");
        var row = Rows(frame).Filter(new() { HasText = "Text 60" });
        var before = await TopAsync(row);
        await ElsewhereAsync("UPDATE snippets_snippets SET Title = 'Von dort' WHERE Content = 'Text 60'");
        await ElsewhereAsync("DELETE FROM snippets_snippets WHERE Content IN ('Text 3', 'Text 119')");
        await AddAsync(new Row("neu 1"), new Row("neu 2"), new Row("neu 3"));

        await ReturnAsync(frame);
        await frame.GetByText("neu 3").WaitForAsync();

        Assert.Equal(100, await Rows(frame).CountAsync());
        Assert.Equal("Entwurf", await Field(frame).InputValueAsync());
        Assert.Equal("halber Tit", await title.InputValueAsync());
        Assert.Equal("Von dort", await row.Locator("bdi").TextContentAsync());
        Assert.Equal("INPUT", await frame.EvaluateAsync<string>("document.activeElement.tagName"));
        // Oben kam mehr dazu, als wegfiel. Trotzdem steht alles, wo es stand.
        Assert.InRange(await TopAsync(row) - before, -1.5, 1.5);
        // Der halbe Titel ging nicht schon hinaus.
        Assert.DoesNotContain(Requests, r => r.StartsWith("PATCH", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Row_in_use_never_disappears(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, Many(50));
        await Button(Rows(frame).Nth(49), "Kopieren").FocusAsync();
        await ElsewhereAsync("DELETE FROM snippets_snippets WHERE Content = 'Text 49'");
        await AddAsync(new Row("neu"));

        // Erst rutscht sie aus den gezeigten 50, und gelöscht ist sie auch.
        await ReturnAsync(frame);
        await frame.GetByText("neu", new() { Exact = true }).WaitForAsync();
        Assert.Equal("Text 49", (await PreviewsAsync(frame))[^1]);
        Assert.Equal("Kopieren", await frame.EvaluateAsync<string>("document.activeElement.textContent"));

        // Offen genügt auch.
        await ExpandAsync(frame, 50);
        await Field(frame).FocusAsync();
        await AddAsync(new Row("noch eins"));
        await ReturnAsync(frame);
        await frame.GetByText("noch eins").WaitForAsync();
        Assert.Equal("Text 49", (await PreviewsAsync(frame))[^1]);
    }

    [Theory, InBoth]
    public async Task Failure_stays_quiet_and_the_next_try_repairs(string browser)
    {
        var page = await OpenAsync(browser, "/m/snippets", prepare: async () =>
        {
            await AddAsync(new Row("alt"));
            await RefuseAsync("GET", 503, "Gerade nicht.");
        });
        var frame = await SnippetsAsync(page);
        await frame.Locator(".kasten").GetByText("Gerade nicht.").WaitForAsync();

        await Context.UnrouteAllAsync();
        await ReturnAsync(frame);
        await ShowsAsync(frame, "alt");
        Assert.Equal(0, await Alerts(frame).CountAsync());

        var failed = await HoldAsync(page, "GET", Task.CompletedTask, 503);
        await ReturnAsync(frame);
        await EventuallyAsync(() => failed() > 0, "Es wurde nicht nachgeladen.");
        await Task.Delay(100, Ct);
        await ShowsAsync(frame, "alt");
        Assert.Equal(0, await Alerts(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task Older_answer_never_replaces_a_newer_one(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new Row("alt"));
        var page = frame.Page;
        // Die erste Antwort steht schon fest, kommt aber zuletzt an.
        var gate = new TaskCompletionSource();
        var count = 0;
        var delivered = 0;
        await page.RouteAsync("**/api/snippets**", async route =>
        {
            var first = Interlocked.Increment(ref count) == 1;
            var answer = await route.FetchAsync();
            if (first)
                await gate.Task;
            await route.FulfillAsync(new() { Response = answer });
            Interlocked.Increment(ref delivered);
        });
        await ReturnAsync(frame);
        await EventuallyAsync(() => Requests.Count(r => r.StartsWith("GET /api/snippets", StringComparison.Ordinal)) == 2, "Kein Nachladen.");
        await AddAsync(new Row("neu"));
        await ReturnAsync(frame);
        await ShowsAsync(frame, "neu", "alt");

        gate.SetResult();
        await EventuallyAsync(() => Volatile.Read(ref delivered) == 2, "Die ältere Antwort kam nie an.");
        await Task.Delay(100, Ct);
        await ShowsAsync(frame, "neu", "alt");
    }

    /// <summary>Speichern, Löschen und Nachladen zugleich, und nebenher ein zweites Fenster.</summary>
    [Theory, InBoth]
    public async Task Saving_and_reloading_at_once_loses_and_doubles_nothing(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new Row("alt", AgeMinutes: 5), new Row("weg", AgeMinutes: 6));
        var page = frame.Page;
        var gate = new TaskCompletionSource();
        var count = 0;
        await page.RouteAsync("**/api/snippets**", async route =>
        {
            // Die Liste ist schon gelesen, bevor gespeichert und gelöscht wird, und kommt danach an.
            if (route.Request.Method != "GET" || Interlocked.Increment(ref count) > 1)
            {
                await route.FallbackAsync();
                return;
            }
            var answer = await route.FetchAsync();
            await gate.Task;
            await route.FulfillAsync(new() { Response = answer });
        });
        await ReturnAsync(frame);
        await EventuallyAsync(() => Requests.Count(r => r.StartsWith("GET /api/snippets", StringComparison.Ordinal)) == 2, "Kein Nachladen.");
        await Field(frame).FillAsync("neu");
        await Button(frame, "Speichern").ClickAsync();
        await ShowsAsync(frame, "neu", "alt", "weg");
        await ExpandAsync(frame, 2);
        await Button(Rows(frame).Nth(2), "Löschen").ClickAsync();
        await Button(frame.GetByRole(AriaRole.Group, new() { Name = "Wirklich löschen?" }), "Löschen").ClickAsync();
        await ShowsAsync(frame, "neu", "alt");
        gate.SetResult();
        await Task.Delay(200, Ct);
        await ShowsAsync(frame, "neu", "alt");
        await page.UnrouteAllAsync();

        // Umgekehrt: Das Speichern ist auf dem Server fertig, die Antwort kommt erst nach dem Nachladen.
        gate = new();
        await page.RouteAsync("**/api/snippets**", async route =>
        {
            if (route.Request.Method != "POST")
            {
                await route.FallbackAsync();
                return;
            }
            var answer = await route.FetchAsync();
            await gate.Task;
            await route.FulfillAsync(new() { Response = answer });
        });
        await Field(frame).FillAsync("zuletzt");
        await Button(frame, "Speichern").ClickAsync();
        await EventuallyAsync(() => Requests.Count(r => r.StartsWith("POST /api/snippets", StringComparison.Ordinal)) == 2, "Nicht gespeichert.");
        var other = await Context.NewPageAsync();
        await other.GotoAsync("/m/snippets");
        var second = await SnippetsAsync(other);
        await ShowsAsync(second, "zuletzt", "neu", "alt");
        await ReturnAsync(frame);
        await ShowsAsync(frame, "zuletzt", "neu", "alt");
        gate.SetResult();
        await frame.WaitForFunctionAsync("() => document.querySelector('textarea').value === ''");
        await ShowsAsync(frame, "zuletzt", "neu", "alt");
    }

    [Theory, InBoth]
    public async Task Answer_for_a_row_that_is_gone_is_ignored(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new("eins"), new("zwei", AgeMinutes: 1));
        var page = frame.Page;
        var gate = new TaskCompletionSource();
        var held = await HoldAsync(page, "PATCH", gate.Task);
        await ExpandAsync(frame);
        await Button(frame, "Anpinnen").ClickAsync();
        await EventuallyAsync(() => held() > 0, "Das Anpinnen ging nicht hinaus.");
        await ExpandAsync(frame);
        await Field(frame).FocusAsync();
        await ElsewhereAsync("DELETE FROM snippets_snippets WHERE Content = 'eins'");
        await ReturnAsync(frame);
        await ShowsAsync(frame, "zwei");

        gate.SetResult();
        await Task.Delay(200, Ct);
        await ReturnAsync(frame);
        await ShowsAsync(frame, "zwei");
    }

    private static Task<double> TopAsync(ILocator element) => element.EvaluateAsync<double>("e => e.getBoundingClientRect().top");
}
