using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was der Nutzer währenddessen tut: abbrechen, weggehen, sich abmelden, jemand anderen an den Rechner lassen.</summary>
public sealed class DateienAwayTests(Browsers browsers) : DateienTest(browsers)
{
    private const string OtherUser = "In diesem Browser ist jetzt jemand anderes angemeldet. Lade die Seite neu.";

    /// <summary>Kein Teil landet bei einer anderen Person, auch wenn sie sich mitten im Upload im selben Browser anmeldet.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, false)]
    [InlineData(Browsers.WebKit, false)]
    [InlineData(Browsers.Chromium, true)]
    [InlineData(Browsers.WebKit, true)]
    public async Task Another_user_gets_no_part_of_it(string browser, bool elsewhere)
    {
        var frame = await OpenFilesAsync(browser);
        var page = frame.Page;
        var files = new[] { OwnFile("a.bin", 3 * Part), OwnFile("b.bin", 5) };
        var (arrived, gate) = (new TaskCompletionSource(), new TaskCompletionSource());
        var refused = 0;
        Intercept = async (http, next) =>
        {
            if (IsPart(http) && http.Request.Query["offset"] == $"{Part}")
            {
                arrived.TrySetResult();
                await gate.Task;
            }
            await next();
            if (http.Response.StatusCode == 409)
                Interlocked.Increment(ref refused);
        };
        await ChooseAsync(frame, files);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        if (elsewhere)
            await LeaveAsync(page);

        await SignInAsync("berta");
        gate.SetResult();
        await ShowsAsync(frame, "uploads", $"a.bin: {OtherUser}", "b.bin: 5 Byte, wartet");

        Assert.Empty(await StoredAsync("berta"));
        // Der Teil, der schon unterwegs war, gehört noch anna. Danach kam nichts mehr an.
        Assert.Equal($"a.bin|{3 * Part}|{2 * Part}", Assert.Single(await StoredAsync())[..^65]);
        Assert.Equal(1, Created);
        Assert.InRange(refused, 1, 5);
        var before = Requests.Count(r => r.Contains("/api/dateien", StringComparison.Ordinal));
        await page.WaitForTimeoutAsync(1500);
        Assert.Equal(before, Requests.Count(r => r.Contains("/api/dateien", StringComparison.Ordinal)));

        // Ist anna wieder da, geht es an derselben Stelle weiter, und bei berta liegt weiterhin nichts.
        await SignInAsync("anna");
        if (elsewhere)
            Assert.Same(frame, await ReturnAsync(page));
        await Button(Uploads(frame).First, "Erneut versuchen").ClickAsync();
        await ShowsAsync(frame, "uploads");
        Assert.Equal(files.Select(Complete), await StoredAsync());
        Assert.Empty(await StoredAsync("berta"));
    }

    /// <summary>Inzwischen kann ein anderes Gerät etwas abgelegt haben.</summary>
    [Theory, InBoth]
    public async Task Coming_back_to_a_running_upload_shows_the_current_list(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var (arrived, gate) = (new TaskCompletionSource(), new TaskCompletionSource());
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
            {
                arrived.TrySetResult();
                await gate.Task;
            }
            await next();
        };
        await ChooseAsync(frame, OwnFile("a.bin", 5));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        await LeaveAsync(frame.Page);
        await AddAsync(new Stored("b.txt", "zwei"u8.ToArray()));

        Assert.Same(frame, await ReturnAsync(frame.Page));

        await ShowsAsync(frame, "dateien", "b.txt: 4 Byte, gerade eben, noch 7 Tage");
        gate.SetResult();
        await ShowsAsync(frame, "uploads");
    }

    [Theory, InBoth]
    public async Task Cancelled_upload_is_deleted_and_the_next_one_starts(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var files = new[] { OwnFile("a.bin", 2 * Part), OwnFile("b.bin", 5), OwnFile("c.bin", 6) };
        var (arrived, gate) = (new TaskCompletionSource(), new TaskCompletionSource());
        Intercept = async (http, next) =>
        {
            if (IsPart(http) && http.Request.Query["offset"] == $"{Part}")
            {
                // Bricht die Seite einen Upload ab, der noch hinausgeht, bleibt WebKit für Linux oft ganz stehen, auch ohne Toolbox. Dort
                // bricht sie deshalb erst ab, wenn alles hier ist und nur die Antwort fehlt.
                if (IsWebKitOnLinux(browser))
                    await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
                arrived.TrySetResult();
                await Task.WhenAny(gate.Task, Task.Delay(Timeout.Infinite, http.RequestAborted));
            }
            await next();
        };
        await ChooseAsync(frame, files);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        // Einer, der noch wartet, und der, der gerade läuft.
        await Button(Uploads(frame).Nth(1), "Abbrechen").ClickAsync();
        Assert.Equal("Dateien auswählen", await FocusAsync(frame));
        await Button(Uploads(frame).Nth(0), "Abbrechen").ClickAsync();

        await ShowsAsync(frame, "dateien", "c.bin: 6 Byte, gerade eben, noch 7 Tage");
        Assert.Equal("Dateien auswählen", await FocusAsync(frame));
        await EventuallyAsync(() => Directory.GetFiles(Folder).Length == 1, "Vom abgebrochenen Upload liegt noch etwas auf dem Server.");
        Assert.Equal([Complete(files[2])], await StoredAsync());
        gate.SetResult();
    }

    /// <summary>Die Anmeldung der Datei ist noch unterwegs, der Server legt sie aber an.</summary>
    [Theory, InBoth]
    public async Task Cancelling_while_the_file_is_announced_leaves_nothing_behind(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var (arrived, gate) = (new TaskCompletionSource(), new TaskCompletionSource());
        Intercept = async (http, next) =>
        {
            if (http.Request.Method == "POST")
            {
                arrived.TrySetResult();
                await gate.Task;
            }
            await next();
        };
        await ChooseAsync(frame, OwnFile("a.bin", 5));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        await Button(Uploads(frame), "Abbrechen").ClickAsync();
        gate.SetResult();

        await EventuallyAsync(() => Requests.Any(r => r.StartsWith("DELETE /api/dateien/", StringComparison.Ordinal)), "Die Datei blieb auf dem Server.");
        await EventuallyAsync(() => StoredAsync().GetAwaiter().GetResult().Length == 0, "Die Datei blieb auf dem Server.");
        Assert.Empty(Offsets);
    }

    [Theory, InBoth]
    public async Task Upload_goes_on_while_the_user_is_elsewhere(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var page = frame.Page;
        var file = OwnFile("gross.iso", 3 * Part + 7);
        var (arrived, gate) = (new TaskCompletionSource(), new TaskCompletionSource());
        Intercept = async (http, next) =>
        {
            if (IsPart(http) && http.Request.Query["offset"] == $"{2 * Part}")
            {
                arrived.TrySetResult();
                await gate.Task;
            }
            await next();
        };
        await ChooseAsync(frame, file);
        await Uploads(frame).First.WaitForAsync();

        // Zwei Teile gehen hinaus, während die Seite nicht zu sehen ist.
        await LeaveAsync(page);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Same(frame, await ReturnAsync(page));
        gate.SetResult();

        await ShowsAsync(frame, "dateien", "gross.iso: 60 MB, gerade eben, noch 7 Tage");
        Assert.Equal([0, Part, 2 * Part, 3 * Part], Offsets);
        Assert.Equal(1, Created);
        Assert.Equal([Complete(file)], await StoredAsync());
    }

    [Theory, InBoth]
    public async Task Upload_can_finish_while_the_user_is_elsewhere(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var page = frame.Page;
        var file = OwnFile("gross.iso", 2 * Part + 7);
        var gate = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
                await gate.Task;
            await next();
        };
        await ChooseAsync(frame, file);
        await Uploads(frame).First.WaitForAsync();

        await LeaveAsync(page);
        gate.SetResult();
        // Danach hält die Seite nichts mehr offen.
        await page.WaitForFunctionAsync("() => !document.querySelector('iframe[title]')");

        Assert.Equal([Complete(file)], await StoredAsync());
        await ShowsAsync(await ReturnAsync(page), "dateien", "gross.iso: 40 MB, gerade eben, noch 7 Tage");
    }

    [Theory, InBoth]
    public async Task Failure_waits_for_the_user_to_come_back(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var page = frame.Page;
        var gate = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
            {
                await gate.Task;
                await RefuseAsync(http, 507, "Auf dem Server ist kein Platz mehr.");
            }
            else
            {
                await next();
            }
        };
        await ChooseAsync(frame, OwnFile("a.bin", 5));
        await Uploads(frame).First.WaitForAsync();
        await LeaveAsync(page);
        gate.SetResult();
        await ShowsAsync(frame, "uploads", "a.bin: Auf dem Server ist kein Platz mehr.");

        Assert.Same(frame, await ReturnAsync(page));
        await Button(Uploads(frame), "Entfernen").ClickAsync();
        await EventuallyAsync(() => StoredAsync().GetAwaiter().GetResult().Length == 0, "Die Datei blieb auf dem Server.");

        // Damit ist die Seite fertig und schließt beim nächsten Wechsel.
        await LeaveAsync(page);
        await page.WaitForFunctionAsync("() => !document.querySelector('iframe[title]')");
    }

    [Theory, InBoth]
    public async Task Signing_out_cancels_uploads(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var page = frame.Page;
        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        var arrived = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
            {
                arrived.TrySetResult();
                http.RequestAborted.Register(() => cancelled.TrySetResult());
                // Über HTTP/1.1 merkt der Server erst, dass niemand mehr da ist, wenn er alles gelesen hat, was noch unterwegs war.
                await http.Request.Body.CopyToAsync(Stream.Null).ContinueWith(_ => { }, TaskScheduler.Default);
                await cancelled.Task;
            }
            await next();
        };
        await ChooseAsync(frame, OwnFile("a.bin", 2 * Part));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        await page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).ClickAsync();

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        await page.WaitForTimeoutAsync(1000);
        Assert.Equal([0], Offsets);
    }
}
