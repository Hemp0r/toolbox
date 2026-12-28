using System.Collections.Concurrent;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Seite des Moduls "dokumente": mit seiner echten API oder, mit <see cref="Answer"/>, mit einer vorgegebenen Antwort.</summary>
public abstract class DokumenteTest(Browsers browsers) : ModulePageTest(browsers, "dokumente")
{
    private protected override ToolboxFactory CreateToolbox() => new(["dokumente"]) { Packages = ["probe"], Mcp = false };

    /// <summary>Was seit <see cref="Answer"/> an das Modul ging: der Pfad ab der API mit Abfrage, und der Body.</summary>
    protected ConcurrentQueue<(string Url, byte[] Body)> Sent { get; } = [];

    /// <summary>Antwortet ab jetzt selbst. Mit "gate" erst, wenn der Test es erlaubt.</summary>
    protected void Answer(int status = 200, byte[]? body = null, string? detail = null, string type = "application/pdf", Task? gate = null)
        => Intercept = async (http, _) =>
        {
            using var sent = new MemoryStream();
            await http.Request.Body.CopyToAsync(sent, http.RequestAborted);
            Sent.Enqueue(($"{http.Request.Path.Value!["/api/dokumente/".Length..]}{Uri.UnescapeDataString(http.Request.QueryString.Value!)}", sent.ToArray()));
            if (gate is not null)
                await gate.WaitAsync(http.RequestAborted);
            if (status != 200)
            {
                await RefuseAsync(http, status, detail);
                return;
            }
            http.Response.ContentType = type;
            await http.Response.Body.WriteAsync(body ?? new byte[2_100_000], http.RequestAborted);
        };

    protected async Task<IFrame> OpenDocumentsAsync(string browser, string path = "", int width = 1280)
        => await DocumentsAsync(await OpenAsync(browser, $"/m/dokumente{path}", width));

    /// <summary>Die Seite, sobald sie eines ihrer Werkzeuge zeigt.</summary>
    protected static async Task<IFrame> DocumentsAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync(".modul:not([hidden]) > iframe[title=Dokumente]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForSelectorAsync("body > section:not([hidden]) h1");
        return frame;
    }

    protected static FilePayload Pdf(string name, byte[] content) => new() { Name = name, MimeType = "application/pdf", Buffer = content };

    protected static ILocator Button(IFrame frame, string name) => Button(frame.Locator("body"), name);

    protected static ILocator Button(ILocator inside, string name)
        => inside.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    protected static ILocator Alert(IFrame frame) => frame.Locator(".kit-message.error").Filter(new() { Visible = true });

    protected static ILocator Result(IFrame frame) => frame.Locator("[aria-label=Ergebnis]").Filter(new() { Visible = true });

    protected static async Task AlertsAsync(IFrame frame, string expected)
    {
        await Alert(frame).WaitForAsync();
        Assert.Equal(expected, await Alert(frame).TextContentAsync());
    }

    protected static async Task<(string Name, byte[] Content)> DownloadAsync(IFrame frame, Func<Task> click)
    {
        var download = await frame.Page.RunAndWaitForDownloadAsync(click);
        return (download.SuggestedFilename, await File.ReadAllBytesAsync((await download.PathAsync())!, Ct));
    }

    /// <summary>Läuft noch etwas, fragt der Browser, ob er zur Anmeldung gehen darf. Der Nutzer bleibt ab jetzt.</summary>
    protected static async Task StayAsync(IFrame frame)
    {
        frame.Page.Dialog += (_, dialog) => _ = dialog.DismissAsync();
        // Gefragt wird nur, wer die Seite schon einmal angeklickt hat.
        await frame.Locator("h1:visible").ClickAsync();
    }

    /// <summary>Ob etwas breiter ist als das Handy oder zu klein für einen Finger.</summary>
    protected static async Task FitsAsync(IFrame frame)
    {
        Assert.True(await frame.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        Assert.Empty(await frame.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('button')].filter(b => b.offsetParent && b.getBoundingClientRect().height < 40).map(b => b.textContent)"));
    }
}
