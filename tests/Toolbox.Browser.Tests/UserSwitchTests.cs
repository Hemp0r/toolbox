using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>
/// Ein Tab wartet noch auf eine Antwort, im anderen meldet sich jemand anderes an oder ab. Welches Cookie danach gilt, entscheidet
/// der Browser. Darum hier in echten Browsern, alle Stellen dazwischen prüft SessionSwitchTests.
/// </summary>
public sealed class UserSwitchTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string Get = "fetch('/api/me?warte')";
    private const string Upload = "fetch('/api/probe/echo/a?warte', { method: 'PUT', body: new Blob([new Uint8Array(100_000)]) })";

    private readonly Hold _hold = new();

    [Theory]
    [InlineData(Browsers.Chromium, Get)]
    [InlineData(Browsers.Chromium, Upload)]
    [InlineData(Browsers.WebKit, Get)]
    [InlineData(Browsers.WebKit, Upload)]
    public async Task Late_answer_does_not_bring_back_the_previous_user(string browser, string request)
    {
        var page = await OpenHoldingAsync(browser);
        var late = await StartAsync(page, request);

        var second = await Context.NewPageAsync();
        await SignInAsync(second, "berta");
        await ArriveAsync(late);

        Assert.Equal("berta", await NameAsync(page));
        Assert.Equal("berta", await NameAsync(second));
    }

    [Theory, InBoth]
    public async Task Late_answer_does_not_undo_logging_out(string browser)
    {
        var page = await OpenHoldingAsync(browser);
        var late = await StartAsync(page, Get);

        var second = await Context.NewPageAsync();
        await second.GotoAsync("/api/me");
        Assert.Equal(204, await second.EvaluateAsync<int>("fetch('/logout', { method: 'POST' }).then(r => r.status)"));
        await ArriveAsync(late);

        Assert.Equal("401", await NameAsync(page));
    }

    /// <summary>Ein Cookie mit "__Host-" löscht der Browser nur, wenn auch die Antwort dazu alle Regeln dafür einhält.</summary>
    [Theory, InBoth]
    public async Task Signing_in_and_out_clears_what_earlier_sessions_left(string browser)
    {
        var page = await OpenHoldingAsync(browser);
        var late = await StartAsync(page, Get);
        var second = await Context.NewPageAsync();
        await SignInAsync(second, "berta");
        await ArriveAsync(late);
        // Die Anmeldung, bertas letzte Nutzung und die von anna aus der späten Antwort.
        var before = await CookieNamesAsync();
        Assert.Equal(3, before.Length);

        await SignInAsync(second, "carl");

        var after = await CookieNamesAsync();
        Assert.Equal(2, after.Length);
        Assert.Equal(["__Host-toolbox"], after.Intersect(before));
        Assert.Equal(204, await second.EvaluateAsync<int>("fetch('/logout', { method: 'POST' }).then(r => r.status)"));
        Assert.Empty(await CookieNamesAsync());
    }

    private async Task<string[]> CookieNamesAsync() => [.. (await Context.CookiesAsync()).Select(c => c.Name).Order()];

    /// <summary>Über die Anmeldung, die auch der Nutzer benutzt.</summary>
    private async Task SignInAsync(IPage page, string name)
    {
        Toolbox.Authelia.Subject = $"sub-{name}";
        Toolbox.Authelia.Username = name;
        await page.GotoAsync("/login?returnUrl=/api/me");
        Assert.Equal(name, await NameAsync(page));
    }

    private async Task<IPage> OpenHoldingAsync(string browser)
    {
        var recorder = Toolbox.ReplaceServices!;
        Toolbox.ReplaceServices = services =>
        {
            recorder(services);
            services.AddSingleton<IStartupFilter>(_hold);
        };
        var page = await OpenAsync(browser, "/api/me");
        Assert.Equal("anna", await NameAsync(page));
        return page;
    }

    /// <summary>Schickt die Anfrage ab und wartet, bis die Antwort fertig ist und nur noch auf den Weg muss.</summary>
    private async Task<Task<int>> StartAsync(IPage page, string request)
    {
        var answer = page.EvaluateAsync<int>($"{request}.then(async r => {{ await r.arrayBuffer(); return r.status; }})");
        await _hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        return answer;
    }

    private async Task ArriveAsync(Task<int> late)
    {
        _hold.Release.SetResult();
        Assert.Equal(200, await late);
        // Sonst prüfte der Test nichts: Die späte Antwort muss dem Browser wirklich ein Cookie gegeben haben.
        var name = Assert.Single(_hold.Cookies).Split('=')[0];
        Assert.Contains(await Context.CookiesAsync(), c => c.Name == name);
    }

    /// <returns>Der Status, wenn niemand angemeldet ist.</returns>
    private static Task<string> NameAsync(IPage page)
        => page.EvaluateAsync<string>("fetch('/api/me').then(async r => r.ok ? (await r.json()).name : `${r.status}`)");

    /// <summary>Hält die Antwort auf "?warte" an, wenn alle ihre Kopfzeilen schon feststehen.</summary>
    private sealed class Hold : IStartupFilter
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string[] Cookies { get; private set; } = [];

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, pipeline) =>
            {
                // Zuerst angemeldet, läuft es zuletzt.
                if (context.Request.Query.ContainsKey("warte"))
                    context.Response.OnStarting(() =>
                    {
                        Cookies = [.. context.Response.Headers.SetCookie.OfType<string>()];
                        Reached.TrySetResult();
                        return Release.Task.WaitAsync(context.RequestAborted);
                    });
                return pipeline(context);
            });
            next(app);
        };
    }
}
