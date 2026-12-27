using System.Text.Json;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was ein Modul nicht kann, auch wenn es das SDK umgeht.</summary>
public sealed class EscapeTests(Browsers browsers) : BrowserTest(browsers)
{
    /// <summary>Öffnet einen eigenen Kanal, wie es ein Modul ohne das SDK täte. "ask(f, args)" ergibt die ganze Antwort.</summary>
    private const string OwnChannel = """
        async () => {
            const port = await new Promise(done => {
                addEventListener('message', function on(e) { if (e.data?.toolbox === 'port') { removeEventListener('message', on); done(e.ports[0]); } });
                parent.postMessage({ toolbox: 'hello', protocol: 1 }, '*');
            });
            const waiting = new Map();
            port.onmessage = ({ data }) => waiting.get(data.id)?.(data);
            let id = 1000;
            window.port = port;
            window.ask = (f, args) => new Promise(done => { waiting.set(++id, done); port.postMessage({ id, f, args }); });
        }
        """;

    public static TheoryData<string, string> Paths()
    {
        string[] paths =
        [
            "../tokens", "..", "../../tokens", "/api/tokens", "%2e%2e/tokens", "%2E%2E/tokens", ".%2e/tokens", "..%2ftokens", "..%252ftokens",
            "..%25252525252ftokens", "a/..%2f..%2ftokens", "a%2f..%2f..%2ftokens", "..\\tokens", "..%5ctokens", "\\tokens", "\\\\example.com", "//example.com/x",
            "https://example.com/x", "https://example.com/api/probe/ping", "//example.com/api/probe/ping", "http:/api/tokens", "https:/api/tokens", "javascript:alert(1)", ".\t./tokens", "\n../tokens",
            "../probe2/ping", "../probe2", "/api/probe2/ping", "/api/probe", "%zz",
        ];
        var data = new TheoryData<string, string>();
        foreach (var browser in new[] { Browsers.Chromium, Browsers.WebKit })
            data.Add(browser, JsonSerializer.Serialize(paths));
        return data;
    }

    [Theory, MemberData(nameof(Paths))]
    public async Task No_path_leaves_the_module(string browser, string json)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        var paths = JsonSerializer.Deserialize<string[]>(json)!;
        var before = Requests.Count();

        foreach (var path in paths)
        {
            foreach (var call in new[] { "get(arg)", "post(arg, 'x')", "upload(arg, 'x')", "stream(arg)" })
                Assert.True((await ErrorAsync(frame, $"sdk.api.{call}", path)).StartsWith("400 ", StringComparison.Ordinal), $"{call}: {path}");
            Assert.True((await ErrorAsync(frame, "sdk.file(arg)", path)).StartsWith("400 ", StringComparison.Ordinal), $"file: {path}");
        }

        await frame.EvaluateAsync(OwnChannel);
        foreach (var path in paths)
            Assert.Equal(400, await frame.EvaluateAsync<int>("path => ask('send', { method: 'GET', path }).then(a => a.error?.status ?? 0)", path));
        Assert.Equal(before, Requests.Count());
    }

    [Theory, InBoth]
    public async Task Harmless_paths_stay_allowed(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        foreach (var path in new[] { "echo/a..b", "echo/100%25", "echo/a%2fb", "echo/...", "echo/x?to=../../tokens", "./ping", "echo/a/../b" })
            Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get(arg)", path));
    }

    [Theory, InBoth]
    public async Task Redirect_to_the_core_gives_nothing(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        foreach (var status in new[] { 302, 307 })
            foreach (var call in new[] { "get(arg)", "post(arg, 'x')", "upload(arg, 'x')", "stream(arg)" })
                Assert.StartsWith("502 ", await ErrorAsync(frame, $"sdk.api.{call}", $"redirect?status={status}&to=%2Fapi%2Ftokens"));

        Assert.DoesNotContain(Requests, r => r.Contains("/api/tokens", StringComparison.Ordinal) && !r.Contains("redirect", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Page_has_no_session_and_no_way_out(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        var outside = 0;
        await Context.RouteAsync("https://example.com/**", route =>
        {
            Interlocked.Increment(ref outside);
            return route.FulfillAsync(new() { Body = "" });
        });
        var before = Requests.ToList();

        var results = await frame.EvaluateAsync<Dictionary<string, string>>("""
            async () => {
                const results = {};
                const attempt = async (name, run) => { try { results[name] = String(await run()); } catch (e) { results[name] = 'gesperrt'; } };
                const load = (tag, set) => new Promise((done, fail) => {
                    const e = document.createElement(tag); e.onload = () => done('geladen'); e.onerror = fail; set(e); document.head.append(e);
                });
                await attempt('Cookie', () => document.cookie);
                await attempt('Speicher', () => localStorage.length);
                await attempt('Sitzungsspeicher', () => sessionStorage.length);
                await attempt('Rahmen', () => parent.document.title);
                await attempt('Adresse', () => parent.location.href);
                await attempt('fetch', () => fetch('/api/me'));
                await attempt('fetch außen', () => fetch('https://example.com/a', { mode: 'no-cors' }));
                await attempt('Beacon', () => navigator.sendBeacon('https://example.com/b') && Promise.reject());
                await attempt('Bild', () => load('img', e => e.src = 'https://example.com/c.png'));
                await attempt('Skript', () => load('script', e => e.src = 'https://example.com/d.js'));
                await attempt('Stil', () => load('link', e => { e.rel = 'stylesheet'; e.href = 'https://example.com/e.css'; }));
                await attempt('Schrift', () => new FontFace('x', 'url(https://example.com/f.woff2)').load());
                await attempt('eval', () => (0, eval)('1'));
                await attempt('EventSource', () => new Promise((done, fail) => { const s = new EventSource('/api/probe/stream'); s.onopen = done; s.onerror = fail; }));
                await attempt('Fenster', () => { if (!open('https://example.com/g')) throw 0; });
                await attempt('oben', () => { top.location = 'https://example.com/h'; return new Promise((_, fail) => setTimeout(fail, 300)); });
                const inner = Object.assign(document.createElement('iframe'), { src: 'https://example.com/j' });
                document.body.append(inner);
                const own = Object.assign(document.createElement('iframe'), { src: '/tokens' });
                document.body.append(own);
                await new Promise(done => setTimeout(done, 500));
                return results;
            }
            """);

        // Zuletzt, denn danach zeigt der iframe nur noch eine Fehlerseite.
        await frame.EvaluateAsync("""
            () => setTimeout(() => {
                const form = Object.assign(document.createElement('form'), { action: 'https://example.com/i', method: 'post' });
                document.body.append(form);
                form.submit();
            }, 0)
            """);
        await page.WaitForTimeoutAsync(500);

        Assert.All(results, result => Assert.True(result.Value == "gesperrt", $"{result.Key}: {result.Value}"));
        Assert.Equal(16, results.Count);
        Assert.Equal(0, outside);
        Assert.Equal($"{Origin}/m/probe", page.Url);
        Assert.Single(Context.Pages);
        Assert.Equal(before, Requests);
    }

    /// <summary>Bilder und Skripte darf die Seite von derselben Adresse laden, und WebKit schickt dabei das Cookie mit.</summary>
    [Theory, InBoth]
    public async Task Page_cannot_reach_the_core_past_the_frame(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        await frame.EvaluateAsync("""
            async () => {
                const load = (tag, address) => new Promise(done => {
                    const e = document.createElement(tag);
                    e.onload = e.onerror = e.onloadeddata = done;
                    if (tag === 'link') { e.rel = 'stylesheet'; e.href = address; } else e.src = address;
                    document.body.append(e);
                    setTimeout(done, 1500);
                });
                await Promise.all(['img', 'script', 'link', 'video'].flatMap(tag =>
                    ['/api/probe2/stream?', '/api/probe/redirect?to=%2Fapi%2Fprobe2%2Fstream&'].map(path => load(tag, path + tag))));
                await Promise.all(Array.from({ length: 70 }, (_, i) => load('img', '/login?x=' + i)));
            }
            """);

        Assert.Contains(Requests, r => r.Contains("/api/probe2/stream", StringComparison.Ordinal));
        Assert.Equal((0, 0), (Toolbox.Counts.Waiting, Toolbox.Counts.Cancelled));
        // Sonst sperrte ein Modul alle hinter derselben Adresse von der Anmeldung aus.
        Assert.Equal(302, (await Context.APIRequest.GetAsync("/login", new() { MaxRedirects = 0 })).Status);
    }

    [Theory]
    [InlineData(Browsers.Chromium, "https://example.com/")]
    [InlineData(Browsers.WebKit, "https://example.com/")]
    [InlineData(Browsers.Chromium, "/tokens")]
    [InlineData(Browsers.WebKit, "/tokens")]
    [InlineData(Browsers.Chromium, "/api/me")]
    [InlineData(Browsers.WebKit, "/api/me")]
    public async Task Page_cannot_go_elsewhere(string browser, string target)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        var outside = 0;
        await Context.RouteAsync("https://example.com/**", route =>
        {
            Interlocked.Increment(ref outside);
            return route.FulfillAsync(new() { Body = "" });
        });

        await frame.EvaluateAsync("target => { setTimeout(() => location = new URL(target, document.baseURI), 0); }", target);
        await page.WaitForTimeoutAsync(1000);

        Assert.Equal(0, outside);
        Assert.Equal($"{Origin}/m/probe", page.Url);
        // Höchstens eine Fehlerseite, nie eine Seite mit der Sitzung.
        foreach (var other in page.Frames.Where(f => f != page.MainFrame))
            Assert.DoesNotContain("anna", await other.ContentAsync());
        Assert.DoesNotContain("Neues Token", string.Concat(await Task.WhenAll(page.Frames.Select(f => f.ContentAsync()))));
        // Der Rahmen steht noch.
        await page.GetByRole(AriaRole.Link, new() { Name = "Generatoren" }).ClickAsync();
        await page.WaitForURLAsync("**/generatoren");
    }

    [Theory, InBoth]
    public async Task Second_hello_closes_the_first_channel(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        await frame.EvaluateAsync("sdk.api.stream('stream')");
        await EventuallyAsync(() => Toolbox.Counts.Waiting == 1, "Der Stream läuft nicht.");

        await frame.EvaluateAsync(OwnChannel);

        await EventuallyAsync(() => Toolbox.Counts is { Waiting: 0, Cancelled: 1 }, "Der alte Kanal arbeitet weiter.");
        Assert.Equal("pong", await frame.EvaluateAsync<string>(
            "ask('send', { method: 'GET', path: 'ping' }).then(a => new TextDecoder().decode(a.ok.body))"));
        var before = Requests.Count();
        Assert.Equal("still", await frame.EvaluateAsync<string>(
            "Promise.race([sdk.api.get('ping').then(() => 'geantwortet'), new Promise(done => setTimeout(done, 400, 'still'))])"));
        Assert.Equal(before, Requests.Count());
    }

    [Theory, InBoth]
    public async Task Own_second_file_and_reload_connect_again(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        await frame.ClickAsync("text=Zweite Datei");
        await frame.WaitForSelectorAsync("#zwei");
        await frame.WaitForFunctionAsync("() => window.sdk?.user.then(() => true)");
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));

        await frame.EvaluateAsync("() => { window.alt = true; setTimeout(() => location.reload(), 0); }");
        await frame.WaitForFunctionAsync("() => !window.alt && window.sdk?.user.then(() => true)");
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
    }

    [Theory, InBoth]
    public async Task Hello_from_another_window_is_ignored(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        var answer = await page.EvaluateAsync<string>("""
            () => new Promise(done => {
                addEventListener('message', e => { if (e.data?.toolbox === 'port') done('Kanal'); });
                postMessage({ toolbox: 'hello', protocol: 1 }, '*');
                setTimeout(done, 400, 'nichts');
            })
            """);

        Assert.Equal("nichts", answer);
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
    }

    [Theory, InBoth]
    public async Task Opened_in_a_tab_it_has_no_session(string browser)
    {
        var page = await OpenAsync(browser);
        await ModuleAsync(page);
        var address = await page.EvaluateAsync<string>("document.querySelector('iframe').src");

        await page.GotoAsync(address);
        await page.WaitForFunctionAsync("() => window.sdk");

        Assert.Equal(["gesperrt", "gesperrt", "0"], await page.EvaluateAsync<string[]>("""
            async () => {
                const attempt = run => { try { return Promise.resolve(run()).catch(() => 'gesperrt'); } catch { return 'gesperrt'; } };
                return [await attempt(() => document.cookie), await attempt(() => fetch('/api/me')), await sdk.user.catch(e => String(e.status))];
            }
            """));
    }

    [Theory, InBoth]
    public async Task Html_from_the_own_api_runs_no_script(string browser)
    {
        var page = await OpenAsync(browser);
        var alerts = 0;
        page.Dialog += (_, dialog) =>
        {
            alerts++;
            _ = dialog.DismissAsync();
        };

        await page.GotoAsync("/api/probe/html");
        await page.WaitForTimeoutAsync(300);

        Assert.Equal(0, alerts);
    }

    [Theory, InBoth]
    public async Task Odd_messages_get_a_clear_answer(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync(OwnChannel);
        var before = Requests.Count();

        var answers = await frame.EvaluateAsync<string[]>("""
            async () => {
                const status = async (f, args) => `${f} ${(await ask(f, args)).error?.status}`;
                const get = { method: 'GET', path: 'ping' };
                return [
                    await status('__proto__', {}), await status('constructor', {}), await status('toString', {}), await status('gibtsnicht', {}),
                    await status('send', { method: 'TRACE', path: 'ping' }), await status('send', { method: 'get', path: 'ping' }),
                    await status('send', { method: 'GET', path: 5 }), await status('send', { method: 'GET', path: ['ping'] }), await status('send', { method: 'GET' }),
                    await status('send', { ...get, credentials: 'include' }), await status('send', { ...get, headers: { Authorization: 'x' } }),
                    await status('send', { ...get, headers: { 'Toolbox-Page': '' } }), await status('send', { ...get, headers: { Accept: 'a\r\nb: c' } }),
                    await status('send', { ...get, headers: 'x' }), await status('send', { method: 'POST', path: 'ping', body: { a: 1 } }),
                    await status('read', { call: 5 }), await status('read', { call: '5' }), await status('announce', { text: {} }),
                    await status('register', { id: 'a', name: ' ' }), await status('navigate', { path: '../tokens' }), await status('openLink', { url: 5 }),
                    await status('save', { name: 'a\nb', data: 'x' }), await status('setSetting', { key: 'a' }), await status('setDraft', { text: null }),
                ];
            }
            """);

        Assert.All(answers, answer => Assert.Matches("^(__proto__|constructor|toString|gibtsnicht) 501$|^[a-zA-Z]+ 400$", answer));
        // Unbrauchbares ohne Nummer bleibt ohne Antwort, der Kanal lebt weiter.
        await frame.EvaluateAsync("() => { for (const m of [null, 5, 'x', [], {}, { id: 'a' }, { id: 1, f: 5 }, { id: 1, f: 'send' }, { id: 1, f: 'abort', args: {} }]) port.postMessage(m); }");
        Assert.Equal(before, Requests.Count());
        Assert.Equal("pong", await frame.EvaluateAsync<string>("ask('send', { method: 'GET', path: 'ping' }).then(a => new TextDecoder().decode(a.ok.body))"));
    }
}
