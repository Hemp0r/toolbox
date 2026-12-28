using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>
/// Die Seite des Moduls "bilder". Was sie anzeigt, prüfen die meisten Tests mit gestellten Antworten, denn wie das Modul rechnet, steht in
/// den Tests des Kerns. Ohne <see cref="AnswerAsync"/> antwortet das echte.
/// </summary>
public abstract class BilderTest(Browsers browsers) : BrowserTest(browsers)
{
    protected const string ConvertPath = "/m/bilder";
    protected const string ResizePath = "/m/bilder/groesse";
    protected const string RedactPath = "/m/bilder/verpixeln";
    protected const string MetadataPath = "/m/bilder/metadaten";

    protected const string Waits = "Wartet, eine andere Aufgabe läuft gerade";

    private readonly ConcurrentQueue<Answer> _answers = new();
    private readonly ConcurrentQueue<string> _asked = new();
    private bool _answering;

    /// <param name="RetryAfter">Sekunden, mit denen der Kern um einen neuen Versuch bittet.</param>
    /// <param name="Gate">Erst danach kommt die Antwort an.</param>
    protected sealed record Answer(int Status = 200, string? Detail = null, byte[]? Body = null, int? RetryAfter = null, Task? Gate = null)
    {
        /// <summary>Keine Verbindung.</summary>
        public static readonly Answer None = new(0);
    }

    private protected override ToolboxFactory CreateToolbox() => new(["bilder"])
    {
        Packages = ["probe"], Manifest = json => json["name"] = "Probe", Mcp = false,
    };

    protected async Task<IFrame> OpenPicturesAsync(string browser, string path = ConvertPath, int width = 1280, int height = 800)
        => await PicturesAsync(await OpenAsync(browser, path, width, height));

    /// <summary>Die Seite, sobald sie eine Unterseite zeigt.</summary>
    protected static async Task<IFrame> PicturesAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync(".modul:not([hidden]) > iframe:is([title=Bilder], [title=Pictures])");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForSelectorAsync("form:not([hidden]) h1");
        return frame;
    }

    /// <summary>Beantwortet ab jetzt jede Anfrage der Seite, eine nach der anderen. Danach kommt keine Antwort mehr.</summary>
    protected async Task AnswerAsync(params Answer[] answers)
    {
        foreach (var answer in answers)
            _answers.Enqueue(answer);
        if (_answering)
            return;
        _answering = true;
        await Context.RouteAsync("**/api/bilder/**", async route =>
        {
            _asked.Enqueue(route.Request.Url[(route.Request.Url.IndexOf("/api/bilder/", StringComparison.Ordinal) + "/api/bilder/".Length)..]);
            if (!_answers.TryDequeue(out var answer))
                return;
            try
            {
                if (answer.Gate is not null)
                    await answer.Gate;
                if (answer.Status == 0)
                    await route.AbortAsync();
                else
                    await route.FulfillAsync(Response(answer));
            }
            catch (PlaywrightException)
            {
                // Die Seite hat die Anfrage inzwischen abgebrochen.
            }
        });
    }

    /// <summary>
    /// Wartet, bis so viele Anfragen ankamen. Die Seite zeigt schon vorher, dass sie arbeitet, denn erst liest sie die Datei. Wer in dieser
    /// Lücke abbricht, bekommt eine Antwort weniger als gedacht.
    /// </summary>
    protected Task AskedAsync(int count) => EventuallyAsync(() => Asked.Length >= count, $"Statt {count} kamen {Asked.Length} Anfragen an.");

    private static RouteFulfillOptions Response(Answer answer)
    {
        var headers = new Dictionary<string, string>();
        if (answer.RetryAfter is { } seconds)
            headers["Retry-After"] = $"{seconds}";
        if (answer.Status == 200)
        {
            headers["Content-Type"] = answer.Body![0] == '{' ? "application/json" : "image/jpeg";
            return new() { Status = 200, Headers = headers, BodyBytes = answer.Body };
        }
        // Ohne eigenen Text antwortet etwas davor, etwa nginx.
        headers["Content-Type"] = answer.Detail is null ? "text/html" : "application/problem+json";
        return new()
        {
            Status = answer.Status, Headers = headers,
            Body = answer.Detail is null ? "<h1>Fehler</h1>" : JsonSerializer.Serialize(new { status = answer.Status, detail = answer.Detail }),
        };
    }

    /// <summary>Was die Seite bei gestellten Antworten gefragt hat, ohne "/api/bilder/".</summary>
    protected string[] Asked => [.. _asked];

    /// <summary>Kein echtes Bild, nur der Anfang davon: Daran erkennt die Seite Format, Breite und Höhe.</summary>
    protected static byte[] Jpeg(int width = 1920, int height = 1440, int size = 3_200_000)
    {
        var bytes = new byte[size];
        byte[] start = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3];
        start.CopyTo(bytes, 0);
        return bytes;
    }

    protected static byte[] Png(int width = 1920, int height = 1440, int size = 3_200_000)
    {
        var bytes = new byte[size];
        byte[] start = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height];
        start.CopyTo(bytes, 0);
        return bytes;
    }

    protected static byte[] WebP(int width = 1920, int height = 1440, int size = 3_200_000)
    {
        var bytes = new byte[size];
        "RIFF"u8.CopyTo(bytes);
        "WEBPVP8X"u8.CopyTo(bytes.AsSpan(8));
        (bytes[24], bytes[25], bytes[27], bytes[28]) = ((byte)(width - 1), (byte)((width - 1) >> 8), (byte)(height - 1), (byte)((height - 1) >> 8));
        return bytes;
    }

    /// <summary>Echte Fotos aus den Tests des Kerns.</summary>
    protected static byte[] Photo(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "bilder", name));

    protected static ILocator Shown(IFrame frame, string selector) => frame.Locator($"form:not([hidden]) {selector}");

    /// <summary>Auf der offenen Unterseite. Die anderen haben zum Teil dieselben Felder.</summary>
    protected static ILocator Field(IFrame frame, string label)
        => frame.Locator("form:not([hidden])").GetByLabel(label, new() { Exact = true });

    protected static Task PickAsync(IFrame frame, params (string Name, byte[] Bytes)[] files)
        => Shown(frame, "input[type=file]").SetInputFilesAsync(files.Select(file => new FilePayload
        {
            Name = file.Name, MimeType = "", Buffer = file.Bytes,
        }));

    /// <summary>Lässt Dateien auf die Ablage fallen. Der Dialog nähme hier nur eine.</summary>
    protected static Task DropAsync(IFrame frame, params string[] names) => Shown(frame, ".kit-drop").EvaluateAsync("""
        (zone, names) => {
            const data = new DataTransfer();
            for (const name of names)
                data.items.add(new File([new Uint8Array(1000)], name));
            zone.dispatchEvent(new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
        }
        """, names);

    /// <summary>4,1 MB groß und kein Format, das die Seite kennt.</summary>
    protected static Task PickAsync(IFrame frame, params string[] names) => PickAsync(frame, [.. names.Select(name => (name, new byte[4_100_000]))]);

    protected static ILocator Button(IFrame frame, string name) => frame.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    protected static async Task<bool> HasAsync(IFrame frame, string button) => await Button(frame, button).CountAsync() > 0;

    protected static async Task<string[]> RowsAsync(IFrame frame)
        => await frame.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('form:not([hidden]) li > .kit-text')].map(row => [...row.children].map(part => part.textContent).join(': '))
            """);

    protected static Task RowsAreAsync(IFrame frame, params string[] expected)
        => EventuallyEqualAsync(expected, () => RowsAsync(frame));

    protected static async Task EventuallyEqualAsync<T>(T[] expected, Func<Task<T[]>> read)
    {
        var last = await read();
        for (var i = 0; i < 200 && !expected.SequenceEqual(last); i++)
        {
            await Task.Delay(50, Ct);
            last = await read();
        }
        Assert.Equal(expected, last);
    }

    protected static ILocator Error(IFrame frame) => Shown(frame, ".meldungen > .kit-message.error");

    protected static async Task ErrorIsAsync(IFrame frame, string expected)
    {
        await Error(frame).WaitForAsync();
        Assert.Equal(expected, await Error(frame).TextContentAsync());
    }

    protected static async Task<(string Name, byte[] Bytes)> SaveAsync(IFrame frame, Func<Task> click)
    {
        var download = await frame.Page.RunAndWaitForDownloadAsync(click);
        return (download.SuggestedFilename, await File.ReadAllBytesAsync((await download.PathAsync())!, Ct));
    }

    /// <summary>Sammelt ab jetzt jeden Dateinamen, den die Seite speichern will.</summary>
    protected static List<string> Downloads(IPage page)
    {
        var names = new List<string>();
        page.Download += (_, download) => names.Add(download.SuggestedFilename);
        return names;
    }

    /// <summary>Sammelt ab jetzt alles, was Vorleser hören.</summary>
    protected static Task ListenAsync(IPage page) => page.EvaluateAsync("""
        () => {
            const place = document.querySelector('.nur-vorleser[role=status]');
            window.heard = [];
            new MutationObserver(() => place.textContent && window.heard.push(place.textContent))
                .observe(place, { childList: true, characterData: true, subtree: true });
        }
        """);

    protected static Task<string[]> HeardAsync(IPage page) => page.EvaluateAsync<string[]>("window.heard");

    protected static Task<string> FocusedAsync(IFrame frame) => frame.EvaluateAsync<string>("document.activeElement.textContent");

    /// <summary>Was der Browser an der Seite behält, auch der Entwurf und die Einstellungen aller Module.</summary>
    protected static async Task<string> KeptAsync(IFrame frame)
        => await frame.Page.EvaluateAsync<string>(
            "() => JSON.stringify([location.href, document.title, { ...localStorage }, { ...sessionStorage }, history.state])")
            // Der Entwurf steht nur im Speicher des Rahmens.
            + await frame.EvaluateAsync<string>("""
                async () => {
                    const { draft } = await import(new URL('_toolbox/v1/sdk.js', document.baseURI));
                    return `Entwurf: ${await draft.get()}`;
                }
                """);

    /// <summary>Läuft die Sitzung ab, fragt der Browser, ob er die Seite verlassen soll. Der Nutzer bleibt.</summary>
    protected async Task EndSessionButStayAsync(IFrame frame)
    {
        // Browser fragen nur, wenn der Nutzer hier schon etwas getan hat.
        await Shown(frame, "h1").ClickAsync();
        frame.Page.Dialog += async (_, dialog) => await dialog.DismissAsync();
        EndSession();
    }

    /// <summary>Das iframe ist weg, sobald die Toolbox die Seite geschlossen hat.</summary>
    protected static Task ClosedAsync(IPage page)
        => page.WaitForFunctionAsync("() => !document.querySelector('iframe:is([title=Bilder], [title=Pictures])')");
}
