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
    private readonly List<PendingFetch> _fetches = [];
    private (string Text, Task<Notice> Task)? _lastSend;

    /// <summary>
    /// Gesendet wird, was beim Auslösen in der Zwischenablage liegt, auch wenn vorher noch etwas anderes läuft.
    /// Zweimal derselbe Text kurz nacheinander ist nur ein Snippet.
    /// </summary>
    public async Task<Notice> SendAsync(CancellationToken ct)
    {
        string? text;
        try
        {
            text = await UseClipboardAsync(clipboard.GetTextAsync);
        }
        catch (ActionException ex)
        {
            return new Notice(NotSent, ex.Message, IsError: true);
        }

        if (string.IsNullOrEmpty(text))
            return new Notice(NotSent, "In der Zwischenablage ist kein Text.", IsError: true);
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
            return new Notice(NotSent, "Der Text ist größer als 1 MiB.", IsError: true);
        if (_lastSend is { Task.IsCompleted: false } last && last.Text == text)
            return await last.Task;

        var send = RunAsync(NotSent, async toolbox =>
        {
            await toolbox.CreateSnippetAsync(text, ct);
            return new Notice(
                "An die Toolbox gesendet",
                latestKey() is { } key ? $"Auf jedem Gerät mit {key} abrufbar" : "Auf jedem Gerät abrufbar",
                IsError: false);
        }, ct);
        _lastSend = (text, send);
        try
        {
            return await send;
        }
        finally
        {
            // Den Text nicht länger aufheben als nötig.
            if (_lastSend?.Task == send)
                _lastSend = null;
        }
    }

    public Task<Notice> FetchLatestAsync(CancellationToken ct) => FetchAsync(async toolbox =>
    {
        if (await toolbox.GetLatestContentAsync(ct) is { } content)
            return content;
        // Entweder gibt es keines, oder das Modul läuft nicht. Dann scheitert auch das hier.
        await toolbox.ListSnippetsAsync(1, 1, ct);
        throw new ActionException("Es gibt noch kein Snippet.");
    }, ct);

    public Task<Notice> FetchAsync(Guid id, CancellationToken ct) => FetchAsync(async toolbox =>
    {
        try
        {
            return await toolbox.GetContentAsync(id, ct);
        }
        catch (ToolboxException ex) when (ex.Error == ToolboxError.NotFound)
        {
            throw new ActionException("Das Snippet gibt es nicht mehr.");
        }
    }, ct);

    private async Task<Notice> FetchAsync(Func<ToolboxClient, Task<string>> load, CancellationToken ct)
    {
        PendingFetch fetch;
        try
        {
            fetch = new PendingFetch { Replaces = await UseClipboardAsync(clipboard.GetTextAsync) };
        }
        catch (ActionException ex)
        {
            return new Notice(NotFetched, ex.Message, IsError: true);
        }

        _fetches.Add(fetch);
        try
        {
            return await RunAsync(NotFetched, async toolbox =>
            {
                var content = await load(toolbox);
                if (await UseClipboardAsync(clipboard.GetTextAsync) != fetch.Replaces)
                    throw new ActionException(
                        "Die Zwischenablage hat sich inzwischen geändert und bleibt, wie sie ist.");
                await UseClipboardAsync(async () =>
                {
                    await clipboard.SetTextAsync(content);
                    return true;
                });
                // Für wartende Abrufe zählt das nicht als Änderung durch den Nutzer.
                foreach (var waiting in _fetches)
                    waiting.Replaces = content;
                return new Notice(
                    "In die Zwischenablage kopiert", SingleLine.Of(content, ExcerptLength), IsError: false);
            }, ct);
        }
        finally
        {
            _fetches.Remove(fetch);
        }
    }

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
            return new Notice(failure, Explanation.Of(ex), IsError: true, ex.Error == ToolboxError.NotSignedIn);
        }
        finally
        {
            _turn.Release();
        }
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

    private sealed class PendingFetch
    {
        /// <summary>Der Text, den dieser Abruf ersetzen darf; null, wenn beim Auslösen keiner da war.</summary>
        public string? Replaces { get; set; }
    }

    /// <summary>Die Meldung ist zum Anzeigen gedacht.</summary>
    private sealed class ActionException(string message, Exception? innerException = null)
        : Exception(message, innerException);
}
