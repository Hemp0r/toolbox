using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Hochladen in Teilen, mit allem, was dabei schiefgehen kann.</summary>
public sealed class DateienUploadTests(Browsers browsers) : DateienTest(browsers)
{
    private const string Expired = "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier auf „Erneut versuchen“. Es geht an derselben Stelle weiter.";

    [Theory, InBoth]
    public async Task Upload_starts_at_once_goes_in_parts_and_ends_in_the_list(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var file = OwnFile("gross <b>1.iso", 2 * Part + 5);
        var gate = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http) && http.Request.Query["offset"] == $"{Part}")
                await gate.Task;
            await next();
        };

        await ChooseAsync(frame, file);
        await frame.WaitForFunctionAsync("() => /^20 MB von 40 MB, 49 %$|^[23]\\d.* von 40 MB, [5-9]\\d %$/.test(document.querySelector('#uploads .kit-note')?.textContent)");
        Assert.Equal("gross <b>1.iso", await Uploads(frame).Locator("strong").TextContentAsync());
        Assert.InRange(await frame.EvaluateAsync<int>("() => document.querySelector('#uploads [role=progressbar]').ariaValueNow * 1"), 49, 99);
        gate.SetResult();

        await ShowsAsync(frame, "dateien", "gross <b>1.iso: 40 MB, gerade eben, noch 7 Tage");
        await HeardAsync(frame.Page, "gross <b>1.iso hochgeladen");
        Assert.Equal(0, await Uploads(frame).CountAsync());
        Assert.False(await frame.Locator("#uploads").IsVisibleAsync());
        Assert.Equal([0, Part, 2 * Part], Offsets);
        Assert.Equal([Complete(file)], await StoredAsync());
    }

    [Theory, InBoth]
    public async Task Several_files_go_one_after_the_other_and_empty_ones_too(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var files = new[] { OwnFile("a.bin", 70_000), OwnFile("leer.txt", 0), OwnFile("c.bin", 5) };
        var (running, most) = (0, 0);
        Intercept = async (http, next) =>
        {
            if (!IsPart(http))
            {
                await next();
                return;
            }
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(200);
            await next();
            Interlocked.Decrement(ref running);
        };

        await ChooseAsync(frame, files[0], files[1]);
        await ChooseAsync(frame, files[2]);

        await frame.WaitForFunctionAsync("() => document.querySelectorAll('#dateien li').length === 3");
        Assert.Equal(1, most);
        Assert.Equal(files.Select(Complete), await StoredAsync());
    }

    /// <summary>
    /// Über HTTP/1.1 schickt ein Browser ein PUT von selbst noch einmal, wenn die Verbindung dafür schon benutzt war und ohne Antwort abreißt.
    /// Chromium macht es genauso. Der Server lehnt den Teil dann mit 409 ab, und die Seite macht dahinter weiter.
    /// </summary>
    private static bool RepeatsItself(string browser) => IsWebKitOnLinux(browser);

    [Theory, InBoth]
    public async Task Lost_answer_continues_where_the_server_is(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        await HurryAsync(frame);
        var file = OwnFile("a.bin", Part + 5);
        var lost = 0;
        Intercept = (http, next) => IsPart(http) && Interlocked.Increment(ref lost) == 1 ? LoseAnswerAsync(http, next) : next();

        await ChooseAsync(frame, file);

        await ShowsAsync(frame, "dateien", "a.bin: 20 MB, gerade eben, noch 7 Tage");
        // Der erste Teil war schon da und geht nicht noch einmal hinaus, außer der Browser selbst wiederholt ihn.
        Assert.Equal([0, Part], RepeatsItself(browser) ? Offsets.Distinct() : Offsets);
        Assert.Equal([Complete(file)], await StoredAsync());
    }

    [Theory]
    [InlineData(Browsers.Chromium, 0, null, "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData(Browsers.WebKit, 0, null, "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData(Browsers.Chromium, 502, null, "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData(Browsers.Chromium, 413, null, "Der Reverse Proxy lässt keine Teile von 20 MB durch (client_max_body_size).")]
    [InlineData(Browsers.WebKit, 413, null, "Der Reverse Proxy lässt keine Teile von 20 MB durch (client_max_body_size).")]
    [InlineData(Browsers.Chromium, 507, "Auf dem Server ist kein Platz mehr.", "Auf dem Server ist kein Platz mehr.")]
    [InlineData(Browsers.WebKit, 507, "Auf dem Server ist kein Platz mehr.", "Auf dem Server ist kein Platz mehr.")]
    public async Task Failed_upload_says_why_and_can_be_retried(string browser, int status, string? detail, string message)
    {
        var frame = await OpenFilesAsync(browser);
        await HurryAsync(frame);
        var files = new[] { OwnFile("a.bin", 5), OwnFile("b.bin", 6) };
        string? first = null;
        var tries = 0;
        Intercept = (http, next) =>
        {
            if (!IsPart(http))
                return next();
            first ??= http.Request.Path;
            if (http.Request.Path != first)
                return next();
            tries++;
            if (status != 0)
                return RefuseAsync(http, status, detail);
            http.Abort();
            return Task.CompletedTask;
        };

        await ChooseAsync(frame, files);
        await ShowsAsync(frame, "uploads", $"a.bin: {message}");
        // Nur eine Störung im Netz lohnt neue Versuche, und die anderen Dateien kommen trotzdem dran.
        await ShowsAsync(frame, "dateien", "b.bin: 6 Byte, gerade eben, noch 7 Tage");
        var expected = status is 0 or 502 ? 6 : 1;
        Assert.InRange(tries, expected, status == 0 && RepeatsItself(browser) ? 2 * expected : expected);

        Intercept = null;
        await Button(Uploads(frame).First, "Erneut versuchen").ClickAsync();
        await ShowsAsync(frame, "uploads");
        Assert.Equal(2, Created);
        Assert.Equal(files.Select(Complete), await StoredAsync());
    }

    [Theory, InBoth]
    public async Task Changed_file_is_not_sent(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var gate = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
                await gate.Task;
            await next();
        };
        var (first, second) = (OwnFile("a.bin", 5), OwnFile("b.bin", 6));
        await ChooseAsync(frame, first, second);
        await ShowsAsync(frame, "uploads", "a.bin: 5 Byte von 5 Byte, 100 %", "b.bin: 6 Byte, wartet");

        File.Delete(second);
        gate.SetResult();

        await ShowsAsync(frame, "uploads", "b.bin: Die Datei lässt sich nicht lesen. Ist es ein Ordner, oder wurde sie inzwischen geändert?");
        Assert.Equal([0], Offsets);
    }

    [Theory, InBoth]
    public async Task Rejected_file_shows_the_reason_of_the_server(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        const string reason = "Eine Datei darf höchstens 1 GB groß sein.";
        Intercept = (http, next) => http.Request.Method == "POST" ? RefuseAsync(http, 413, reason) : next();

        await ChooseAsync(frame, OwnFile("a.bin", 5));

        await ShowsAsync(frame, "uploads", $"a.bin: {reason}");
        Assert.Empty(Offsets);
    }

    [Theory, InBoth]
    public async Task Ended_session_pauses_all_uploads_until_the_user_retries(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        // Mit laufendem Upload fragt der Browser, ob er zur Anmeldung gehen darf. Der Nutzer bleibt.
        frame.Page.Dialog += (_, dialog) => _ = dialog.DismissAsync();
        await frame.Locator("h1").ClickAsync();
        var files = new[] { OwnFile("a.bin", Part + 5), OwnFile("b.bin", 5) };
        Intercept = async (http, next) =>
        {
            await next();
            if (IsPart(http) && http.Request.Query["offset"] == "0")
                EndSession();
        };

        await ChooseAsync(frame, files);
        await ShowsAsync(frame, "uploads", $"a.bin: {Expired}", "b.bin: 5 Byte, wartet");
        var asked = Offsets.Length;
        Intercept = null;
        await SignInAsync("anna");
        await Button(Uploads(frame).First, "Erneut versuchen").ClickAsync();

        await ShowsAsync(frame, "uploads");
        Assert.Equal(2, asked);
        Assert.Equal(files.Select(Complete), await StoredAsync());
    }

    [Theory, InBoth]
    public async Task File_gone_from_the_server_starts_again_from_the_beginning(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        await HurryAsync(frame);
        var file = OwnFile("a.bin", Part + 5);
        var gone = false;
        Intercept = async (http, next) =>
        {
            if (IsPart(http) && http.Request.Query["offset"] == $"{Part}" && !gone)
            {
                gone = true;
                await SqlAsync("DELETE FROM dateien_files");
            }
            await next();
        };

        await ChooseAsync(frame, file);
        await frame.Locator("#uploads .kit-message").WaitForAsync();
        Assert.DoesNotContain("Modul", await frame.Locator("#uploads .kit-message").TextContentAsync());
        await Button(Uploads(frame), "Erneut versuchen").ClickAsync();

        await ShowsAsync(frame, "dateien", "a.bin: 20 MB, gerade eben, noch 7 Tage");
        Assert.Equal([0, Part, 0, Part], Offsets);
        Assert.Equal([Complete(file)], await StoredAsync());
    }

    /// <summary>Die Zeile mit dem zuletzt benutzten Knopf verschwindet, während der Nutzer schon in der Leiste ist.</summary>
    [Theory, InBoth]
    public async Task Finished_upload_leaves_the_keyboard_where_the_user_is(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        var gate = new TaskCompletionSource();
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
                await gate.Task;
            await next();
        };
        await ChooseAsync(frame, OwnFile("a.bin", 5));
        await Button(Uploads(frame), "Abbrechen").FocusAsync();
        await frame.Page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).FocusAsync();

        gate.SetResult();
        await ShowsAsync(frame, "dateien", "a.bin: 5 Byte, gerade eben, noch 7 Tage");
        await ShowsAsync(frame, "uploads");

        Assert.Equal("Tokens", await frame.Page.EvaluateAsync<string>("() => document.activeElement.textContent.trim()"));
    }

    [Theory, InBoth]
    public async Task Upload_continues_after_the_module_was_switched_off(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        await HurryAsync(frame);
        var file = OwnFile("a.bin", Part + 5);
        var off = false;
        Intercept = async (http, next) =>
        {
            off |= IsPart(http) && http.Request.Query["offset"] == $"{Part}";
            if (off)
                await RefuseAsync(http, 404, "Not found.");
            else
                await next();
        };

        await ChooseAsync(frame, file);
        await ShowsAsync(frame, "uploads", "a.bin: Das Modul „Dateien“ ist nicht verfügbar. Sobald es wieder da ist, geht es mit „Erneut versuchen“ weiter.");
        Intercept = null;
        await Button(Uploads(frame), "Erneut versuchen").ClickAsync();

        await ShowsAsync(frame, "uploads");
        Assert.Equal(1, Created);
        Assert.Equal([Complete(file)], await StoredAsync());
    }

    /// <summary>Die Pausen selbst, denn alle anderen Tests kürzen sie.</summary>
    [Theory, InBoth]
    public async Task Pauses_grow_before_each_new_try(string browser)
    {
        var frame = await OpenFilesAsync(browser);
        await frame.EvaluateAsync("() => { window.pauses = []; const wait = window.setTimeout; window.setTimeout = (run, time) => { if (time >= 1000) pauses.push(time); return wait(run, 1); }; }");
        Intercept = (http, next) =>
        {
            if (!IsPart(http))
                return next();
            http.Abort();
            return Task.CompletedTask;
        };

        await ChooseAsync(frame, OwnFile("a.bin", 5));
        await ShowsAsync(frame, "uploads", "a.bin: Die Toolbox ist gerade nicht erreichbar.");

        Assert.Equal([1000, 2000, 4000, 8000, 16000], (await frame.EvaluateAsync<int[]>("pauses")).Take(5));
    }
}
