using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was länger läuft: Streams, Abbrechen, Grenzen und das Ende der Seite.</summary>
public sealed class SdkStreamTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string FourStreams = "Promise.all([1, 2, 3, 4].map(() => sdk.api.stream('stream')))";

    [Theory, InBoth]
    public async Task Stream_arrives_in_pieces(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        var first = await frame.EvaluateAsync<string>("""
            async go => {
                window.reader = (await sdk.api.stream(`stream?go=${encodeURIComponent(go)}`)).body.getReader();
                return new TextDecoder().decode((await reader.read()).value);
            }
            """, GoFile);
        Assert.Equal("stück 1\n", first);

        await File.WriteAllTextAsync(GoFile, "", Ct);
        Assert.Equal("stück 2\n|true", await frame.EvaluateAsync<string>(
            "async () => `${new TextDecoder().decode((await reader.read()).value)}|${(await reader.read()).done}`"));
    }

    [Theory, InBoth]
    public async Task Broken_stream_does_not_end_quietly(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.StartsWith("0 ", await ErrorAsync(frame, "sdk.api.stream('half').then(async r => { const reader = r.body.getReader(); while (!(await reader.read()).done); })"));
    }

    [Theory, InBoth]
    public async Task Fifth_stream_is_refused(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        await frame.EvaluateAsync($"async () => {{ window.streams = await {FourStreams}; }}");
        Assert.StartsWith("429 ", await ErrorAsync(frame, "sdk.api.stream('stream')"));

        await frame.EvaluateAsync("streams[0].body.cancel()");
        await EventuallyAsync(() => Toolbox.Counts.Cancelled == 1, "Der Stream läuft im Modul weiter.");
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.stream('stream')"));
    }

    [Theory, InBoth]
    public async Task Abort_reaches_the_module(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        await frame.EvaluateAsync("""
            () => {
                window.stop = new AbortController();
                const seen = call => call.then(() => 'ok', e => e.name);
                window.results = Promise.all([seen(sdk.api.get('slow', { signal: stop.signal })),
                    seen(sdk.api.stream('stream', { signal: stop.signal }).then(r => r.body.getReader()).then(async r => { while (!(await r.read()).done); }))]);
            }
            """);
        await EventuallyAsync(() => Toolbox.Counts.Waiting == 2, "Das Modul hat die Anfragen nicht bekommen.");
        await frame.EvaluateAsync("stop.abort()");

        Assert.Equal(["AbortError", "AbortError"], await frame.EvaluateAsync<string[]>("results"));
        await EventuallyAsync(() => Toolbox.Counts.Cancelled == 2, "Das Modul arbeitet weiter.");
        Assert.Equal("AbortError", (await ErrorAsync(frame, "sdk.api.get('ping', { signal: AbortSignal.abort() })")).Split(' ')[0]);
    }

    [Theory, InBoth]
    public async Task Leaving_the_page_ends_everything(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync($"async () => {{ window.streams = await {FourStreams}; sdk.api.get('slow'); }}");
        await EventuallyAsync(() => Toolbox.Counts.Waiting == 5, "Das Modul hat die Anfragen nicht bekommen.");

        await page.GetByRole(AriaRole.Link, new() { Name = "Andere" }).ClickAsync();
        await EventuallyAsync(() => Toolbox.Counts is { Waiting: 0, Cancelled: 5 }, "Es läuft noch etwas im verlassenen Modul.");

        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        await page.WaitForSelectorAsync("iframe[title=Probe]");
        frame = await ModuleAsync(page);
        Assert.Equal("ok", await ErrorAsync(frame, FourStreams));
    }

    [Theory, InBoth]
    public async Task More_than_32_requests_wait_for_each_other(string browser)
    {
        NeedsHttp2 = true;
        var frame = await ModuleAsync(await OpenAsync(browser));

        await frame.EvaluateAsync("go => { window.all = Promise.all(Array.from({ length: 40 }, () => sdk.api.get(`slow?go=${encodeURIComponent(go)}`))).then(r => r.length); }", GoFile);
        await EventuallyAsync(() => Toolbox.Counts.Waiting == 32, "Es laufen nicht 32 zugleich.");
        await Task.Delay(200, Ct);
        Assert.Equal(32, Toolbox.Counts.Waiting);

        await File.WriteAllTextAsync(GoFile, "", Ct);
        Assert.Equal(40, await frame.EvaluateAsync<int>("all"));
    }

    [Theory, InBoth]
    public async Task Upload_reports_progress(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        var seen = await frame.EvaluateAsync<long[]>("""
            async () => {
                const seen = [];
                const answer = await sdk.api.upload('echo/a', new Blob([new Uint8Array(20_000_000)]), { onProgress: (sent, total) => seen.push(sent, total) });
                return [(await answer.arrayBuffer()).byteLength, ...seen];
            }
            """);

        Assert.Equal(20_000_000, seen[0]);
        Assert.Equal([20_000_000, 20_000_000], seen[^2..]);
    }

    [Theory, InBoth]
    public async Task Over_30_MB_is_refused(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        foreach (var method in new[] { "post", "upload" })
        {
            Assert.Equal("ok", await ErrorAsync(frame, $"sdk.api.{method}('echo/a', new Blob([new Uint8Array(30_000_000)]))"));
            var before = Requests.Count();
            Assert.Equal(
                "413 Die Anfrage ist zu groß, erlaubt sind 30 MB.",
                await ErrorAsync(frame, $"sdk.api.{method}('echo/a', new Blob([new Uint8Array(30_000_001)]))"));
            Assert.Equal(before, Requests.Count());
        }
    }
}
