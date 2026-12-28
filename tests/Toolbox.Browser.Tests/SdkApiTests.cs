using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Anfragen eines Moduls an seine eigene API und seine Dateien.</summary>
public sealed class SdkApiTests(Browsers browsers) : BrowserTest(browsers)
{
    [Theory, InBoth]
    public async Task Every_method_reaches_the_own_api(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        var answers = await frame.EvaluateAsync<string[]>("""
            async () => {
                const seen = async answer => { const r = await answer; return [r.status, r.headers.get('content-language'), r.headers.get('content-type'), await r.text()].join('|'); };
                return [
                    await seen(sdk.api.get('echo/a?b=ä%20c', { headers: { Accept: 'text/plain' } })),
                    await seen(sdk.api.delete('echo/a')),
                    await seen(sdk.api.post('echo/a', { größe: 1 })),
                    await seen(sdk.api.put('echo/a', 'Text', { headers: { 'Content-Type': 'text/plain' } })),
                    await seen(sdk.api.patch('echo/a', new URLSearchParams({ a: 'b c' }))),
                    await seen(sdk.api.post('echo/a', new Uint8Array([64, 65, 66]).subarray(1))),
                    await seen(sdk.api.post('echo/a', new Blob(['Blob'], { type: 'text/x-probe' }))),
                ];
            }
            """);

        Assert.Equal(
            [
                "200|GET|application/octet-stream|", "200|DELETE|application/octet-stream|",
                "200|POST|application/json|{\"größe\":1}", "200|PUT|text/plain|Text",
                "200|PATCH|application/x-www-form-urlencoded;charset=UTF-8|a=b+c",
                "200|POST|application/octet-stream|AB", "200|POST|text/x-probe|Blob",
            ], answers);
        Assert.Contains("GET /api/probe/echo/a?b=%C3%A4%20c", Requests);
        // Was nicht zum Vertrag gehört, kommt nicht an.
        Assert.Null(await frame.EvaluateAsync<string?>("sdk.api.get('echo/a').then(r => r.headers.get('content-location'))"));
    }

    [Theory, InBoth]
    public async Task Upload_with_put_reports_progress(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        var seen = await frame.EvaluateAsync<string[]>("""
            async () => {
                const steps = [];
                const send = async options => {
                    const answer = await sdk.api.upload('echo/a', new Blob([new Uint8Array(3_000_000)]), options);
                    return `${answer.headers.get('content-language')} ${(await answer.arrayBuffer()).byteLength}`;
                };
                return [await send({ method: 'PUT', onProgress: (sent, total) => steps.push([sent, total]) }), await send({ method: 'POST' }), await send(),
                    String(steps.every(([sent, total], i) => total === 3_000_000 && sent <= total && sent >= (steps[i - 1]?.[0] ?? 0))),
                    String(steps.at(-1)?.[0])];
            }
            """);

        Assert.Equal(["PUT 3000000", "POST 3000000", "POST 3000000", "true", "3000000"], seen);
    }

    [Theory, InBoth]
    public async Task Upload_with_another_method_is_refused(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        foreach (var method in new[] { "DELETE", "PATCH", "GET", "put", "", "TRACE" })
            Assert.StartsWith("400 ", await ErrorAsync(frame, "sdk.api.upload('echo/a', 'x', { method: arg })", method));

        Assert.DoesNotContain(Requests, r => r.EndsWith("/api/probe/echo/a", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Form_with_a_file_arrives(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        var text = await frame.EvaluateAsync<string>("""
            async () => {
                const form = new FormData();
                form.append('datei', new File(['Inhalt'], 'a.txt', { type: 'text/plain' }));
                return (await sdk.api.post('echo/a', form)).text();
            }
            """);

        Assert.Contains("name=\"datei\"; filename=\"a.txt\"", text);
        Assert.Contains("Inhalt", text);
    }

    [Theory, InBoth]
    public async Task Failure_carries_status_and_detail(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.Equal("409 Testablehnung", await ErrorAsync(frame, "sdk.api.get('reject')"));
        Assert.Equal("409 Testablehnung", await ErrorAsync(frame, "sdk.api.stream('reject')"));
        Assert.StartsWith("500 ", await ErrorAsync(frame, "sdk.api.get('fail')"));
        Assert.DoesNotContain("geheim", await ErrorAsync(frame, "sdk.api.get('fail')"));
        // Ohne Text für Menschen.
        Assert.Equal("418 Das Modul antwortet mit 418.", await ErrorAsync(frame, "sdk.api.post('ignore', 'x')"));
        Assert.Equal("418 Das Modul antwortet mit 418.", await ErrorAsync(frame, "sdk.api.upload('ignore', new Blob(['x']))"));
    }

    [Theory, InBoth]
    public async Task Failure_without_detail_is_worded_in_English_too(string browser)
    {
        Language = "en-US";
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.Equal("418 The module answers with 418.", await ErrorAsync(frame, "sdk.api.post('ignore', 'x')"));
    }

    [Theory, InBoth]
    public async Task No_connection_is_status_0(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        await Context.RouteAsync("**/api/probe/**", route => route.AbortAsync());

        Assert.StartsWith("0 ", await ErrorAsync(frame, "sdk.api.get('ping')"));
        Assert.StartsWith("0 ", await ErrorAsync(frame, "sdk.api.upload('echo/a', new Blob(['x']))"));
    }

    [Theory, InBoth]
    public async Task Expired_session_leads_to_login_and_back(string browser)
    {
        var page = await OpenAsync(browser, "/m/probe/berlin?tag=2");
        var frame = await ModuleAsync(page);
        EndSession();

        var login = page.WaitForRequestAsync("**/signin-oidc?**");
        await frame.EvaluateAsync("() => { sdk.api.get('ping').catch(() => { }); sdk.api.post('echo/a', 'x').catch(() => { }); }");
        await login;

        await page.WaitForURLAsync("**/m/probe/berlin?tag=2");
        frame = await ModuleAsync(page);
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
        Assert.Single(Requests, r => r.StartsWith("GET /login", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Own_401_does_not(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        Assert.Equal("401 Vom Modul", await ErrorAsync(frame, "sdk.api.get('status/401')"));
        await page.WaitForTimeoutAsync(300);

        Assert.DoesNotContain(Requests, r => r.StartsWith("GET /login", StringComparison.Ordinal));
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
    }

    [Theory, InBoth]
    public async Task File_worker_and_webassembly(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.Equal("Größe", await frame.EvaluateAsync<string>("sdk.file('teil.txt').then(b => new TextDecoder().decode(b))"));
        Assert.Equal(5, await frame.EvaluateAsync<int>("""
            async () => {
                const wasm = await sdk.file('add.wasm');
                const worker = await sdk.worker('worker.js');
                const answer = await new Promise((done, fail) => { worker.onmessage = e => done(e.data); worker.onerror = fail; worker.postMessage(wasm); });
                worker.terminate();
                return answer;
            }
            """));
        Assert.StartsWith("404 ", await ErrorAsync(frame, "sdk.file('fehlt.txt')"));
    }

    [Theory, InBoth]
    public async Task File_gets_a_new_ticket_after_eight_hours(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        // Die Sitzung lebt weiter, solange jemand sie benutzt.
        Toolbox.Clock.Advance(TimeSpan.FromHours(5));
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
        Toolbox.Clock.Advance(TimeSpan.FromHours(4));

        Assert.Equal("ok", await ErrorAsync(frame, "sdk.file('teil.txt')"));
        Assert.Equal(2, Requests.Count(r => r == "GET /api/modules/probe/page"));
    }

    [Theory, InBoth]
    public async Task Old_tab_after_an_update_says_so(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        await frame.EvaluateAsync("parent.postMessage({ toolbox: 'hello', protocol: 2 }, '*')");

        await page.GetByText("Die Toolbox wurde aktualisiert. Lade die Seite neu.").WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Neu laden" }).ClickAsync();
        await page.GetByText("Die Toolbox wurde aktualisiert.").WaitForAsync(new() { State = WaitForSelectorState.Detached });
        await ModuleAsync(page);
    }

    /// <summary>Der Kern lehnt ab, bevor alles oben ist. WebKit meldet das als abgebrochene Verbindung, und daran wäre das Netz schuld.</summary>
    [Theory, InBoth]
    public async Task Ended_session_is_no_network_error_when_uploading(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        page.Dialog += (_, dialog) => _ = dialog.DismissAsync();
        await frame.Locator("body").ClickAsync();
        await frame.EvaluateAsync("() => { sdk.busy(); }");
        EndSession();

        Assert.StartsWith("401 ", await ErrorAsync(frame, "sdk.api.upload('echo/a', new Blob([new Uint8Array(20_000_000)]))"));
    }
}
