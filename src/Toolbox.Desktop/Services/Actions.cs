using System.Text;
using Toolbox.Client;

namespace Toolbox.Desktop.Services;

/// <summary>Senden und Holen. Nur vom UI-Thread aus aufrufen.</summary>
/// <param name="toolbox">null, solange die App nicht eingerichtet ist.</param>
/// <param name="latestKey">Das Tastenkürzel zum Holen, wie man es anzeigt; null, wenn keines wirkt.</param>
public sealed class Actions(Func<ToolboxClient?> toolbox, IClipboard clipboard, Func<string?> latestKey)
{
    private const int MaxBytes = 1024 * 1024;
    private const int ExcerptLength = 34;
    private const string NotSent = "Nichts gesendet";
    private const string NotFetched = "Nichts geholt";

    // Eine nach der anderen: wer sendet und gleich danach holt, meint das eben Gesendete.
    private readonly SemaphoreSlim _turn = new(1);
    private Task<Notice>? _sending;
    private Task<Notice>? _fetchingLatest;

    /// <summary>Läuft das Senden schon, ist es dasselbe noch einmal.</summary>
    public Task<Notice> SendAsync(CancellationToken ct)
        => Once(ref _sending, () => RunAsync(NotSent, async toolbox =>
        {
            var text = await UseClipboardAsync(clipboard.GetTextAsync);
            if (string.IsNullOrEmpty(text))
                throw new ActionException("In der Zwischenablage ist kein Text.");
            if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
                throw new ActionException("Der Text ist größer als 1 MiB.");

            await toolbox.CreateSnippetAsync(text, ct);
            return new Notice(
                "An die Toolbox gesendet",
                latestKey() is { } key ? $"Auf jedem Gerät mit {key} abrufbar" : "Auf jedem Gerät abrufbar",
                IsError: false);
        }, ct));

    public Task<Notice> FetchLatestAsync(CancellationToken ct)
        => Once(ref _fetchingLatest, () => RunAsync(NotFetched, async toolbox =>
        {
            if (await toolbox.GetLatestContentAsync(ct) is { } content)
                return await CopyAsync(content);
            // Entweder gibt es keines, oder das Modul läuft nicht. Dann scheitert auch das hier.
            await toolbox.ListSnippetsAsync(1, 1, ct);
            throw new ActionException("Es gibt noch kein Snippet.");
        }, ct));

    public Task<Notice> FetchAsync(Guid id, CancellationToken ct)
        => RunAsync(NotFetched, async toolbox =>
        {
            try
            {
                return await CopyAsync(await toolbox.GetContentAsync(id, ct));
            }
            catch (ToolboxException ex) when (ex.Error == ToolboxError.NotFound)
            {
                throw new ActionException("Das Snippet gibt es nicht mehr.");
            }
        }, ct);

    private static Task<Notice> Once(ref Task<Notice>? running, Func<Task<Notice>> start)
        => running is { IsCompleted: false } ? running : running = start();

    private async Task<Notice> RunAsync(
        string failure, Func<ToolboxClient, Task<Notice>> action, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            return toolbox() is { } client
                ? await action(client)
                : throw new ActionException("Die App ist noch nicht mit der Toolbox verbunden.");
        }
        catch (ActionException ex)
        {
            return new Notice(failure, ex.Message, IsError: true);
        }
        catch (ToolboxException ex)
        {
            return new Notice(failure, Explanation.Of(ex), IsError: true);
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<Notice> CopyAsync(string content)
    {
        await UseClipboardAsync(async () =>
        {
            await clipboard.SetTextAsync(content);
            return true;
        });
        return new Notice("In die Zwischenablage kopiert", SingleLine.Of(content, ExcerptLength), IsError: false);
    }

    private static async Task<T> UseClipboardAsync<T>(Func<Task<T>> use)
    {
        try
        {
            return await use();
        }
        catch (Exception ex)
        {
            // Je nach System kommt etwas anderes, meist weil eine andere App sie gerade benutzt.
            throw new ActionException("Die Zwischenablage ist gerade nicht verfügbar.", ex);
        }
    }

    /// <summary>Die Meldung ist zum Anzeigen gedacht.</summary>
    private sealed class ActionException(string message, Exception? innerException = null)
        : Exception(message, innerException);
}
