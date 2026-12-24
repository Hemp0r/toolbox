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

    /// <summary>Der zuletzt eingereihte Abruf; null, wenn danach noch ein Senden dazukam.</summary>
    private PendingFetch? _lastFetch;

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
        _lastFetch = null;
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

    public Task<Notice> FetchLatestAsync(CancellationToken ct) => FetchAsync(null, async toolbox =>
    {
        if (await toolbox.GetLatestContentAsync(ct) is { } content)
            return content;
        // Entweder gibt es keines, oder das Modul läuft nicht. Dann scheitert auch das hier.
        await toolbox.ListSnippetsAsync(1, 1, ct);
        throw new ActionException("Es gibt noch kein Snippet.");
    }, ct);

    public Task<Notice> FetchAsync(Guid id, CancellationToken ct) => FetchAsync(id, async toolbox =>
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

    /// <summary>Dasselbe noch einmal, ohne dass sich dazwischen etwas getan hat, ist nur ein Abruf.</summary>
    /// <param name="id">null für das neueste.</param>
    private async Task<Notice> FetchAsync(Guid? id, Func<ToolboxClient, Task<string>> load, CancellationToken ct)
    {
        ClipboardState state;
        try
        {
            state = await UseClipboardAsync(StateAsync);
        }
        catch (ActionException ex)
        {
            return new Notice(NotFetched, ex.Message, IsError: true);
        }
        if (_lastFetch is { } last && last.Id == id && last.Replaces == state)
            return await last.Task;

        var fetch = new PendingFetch { Id = id, Replaces = state };
        _fetches.Add(fetch);
        _lastFetch = fetch;
        fetch.Task = ReplaceClipboardAsync(fetch, load, ct);
        try
        {
            return await fetch.Task;
        }
        finally
        {
            _fetches.Remove(fetch);
            if (_lastFetch == fetch)
                _lastFetch = null;
        }
    }

    private Task<Notice> ReplaceClipboardAsync(
        PendingFetch fetch, Func<ToolboxClient, Task<string>> load, CancellationToken ct)
        => RunAsync(NotFetched, async toolbox =>
        {
            var content = await load(toolbox);
            if (await UseClipboardAsync(StateAsync) != fetch.Replaces)
                throw new ActionException("Die Zwischenablage hat sich inzwischen geändert und bleibt, wie sie ist.");
            var state = await UseClipboardAsync(async () =>
            {
                await clipboard.SetTextAsync(content);
                return clipboard.ChangeCount is { } count ? new ClipboardState(count, null) : new(null, content);
            });
            // Für wartende Abrufe zählt das nicht als Änderung durch den Nutzer.
            foreach (var waiting in _fetches)
                waiting.Replaces = state;
            return new Notice("In die Zwischenablage kopiert", SingleLine.Of(content, ExcerptLength), IsError: false);
        }, ct);

    // Gelesen wird nur, wenn das System nicht mitzählt: macOS kann beim Lesen erst den Nutzer fragen.
    private async Task<ClipboardState> StateAsync()
        => clipboard.ChangeCount is { } count ? new(count, null) : new(null, await clipboard.GetTextAsync());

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

    /// <summary>Woran man erkennt, ob sich die Zwischenablage geändert hat.</summary>
    private readonly record struct ClipboardState(long? Count, string? Text);

    private sealed class PendingFetch
    {
        public required Guid? Id { get; init; }

        /// <summary>Was dieser Abruf ersetzen darf.</summary>
        public required ClipboardState Replaces { get; set; }
        public Task<Notice> Task { get; set; } = null!;
    }

    /// <summary>Die Meldung ist zum Anzeigen gedacht.</summary>
    private sealed class ActionException(string message, Exception? innerException = null)
        : Exception(message, innerException);
}
