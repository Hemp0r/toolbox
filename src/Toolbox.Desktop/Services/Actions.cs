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
    private static string NotSent => T($"Nothing sent");
    private static string NotFetched => T($"Nothing copied");

    // Eine nach der anderen: wer sendet und gleich danach holt, meint das eben Gesendete.
    private readonly SemaphoreSlim _turn = new(1);
    private readonly List<PendingFetch> _fetches = [];
    private (string Text, Task<Notice> Task)? _lastSend;

    /// <summary>Der zuletzt eingereihte Abruf; null, wenn danach noch ein Senden dazukam.</summary>
    private PendingFetch? _lastFetch;

    private int _sends;

    /// <summary>
    /// Gesendet wird, was beim Auslösen in der Zwischenablage liegt, auch wenn vorher noch etwas anderes läuft.
    /// Zweimal derselbe Text kurz nacheinander ist nur ein Snippet.
    /// </summary>
    public async Task<Notice> SendAsync(CancellationToken ct)
    {
        // Beides vor dem Lesen: das kann dauern, und was danach ausgelöst wird, kommt auch danach dran.
        _sends++;
        _lastFetch = null;
        var turn = _turn.WaitAsync(ct);
        string text;
        try
        {
            text = await ReadTextAsync();
        }
        catch (ActionException ex)
        {
            GiveBack(turn);
            return new Notice(NotSent, ex.Message, IsError: true);
        }

        if (_lastSend is { Task.IsCompleted: false } last && last.Text == text)
        {
            GiveBack(turn);
            return await last.Task;
        }

        var send = RunAsync(NotSent, turn, async toolbox =>
        {
            await toolbox.CreateSnippetAsync(text, ct);
            return new Notice(
                T($"Sent to Toolbox"),
                latestKey() is { } key ? T($"Available on every device with {key}") : T($"Available on every device"),
                IsError: false);
        });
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

    public Task<Notice> FetchLatestAsync(CancellationToken ct) => FetchAsync(null, async toolbox =>
    {
        if (await toolbox.GetLatestContentAsync(ct) is { } content)
            return content;
        // Entweder gibt es keines, oder das Modul läuft nicht. Dann scheitert auch das hier.
        await toolbox.ListSnippetsAsync(1, 1, ct);
        throw new ActionException(T($"There is no snippet yet."));
    }, ct);

    public Task<Notice> FetchAsync(Guid id, CancellationToken ct) => FetchAsync(id, async toolbox =>
    {
        try
        {
            return await toolbox.GetContentAsync(id, ct);
        }
        catch (ToolboxException ex) when (ex.Error == ToolboxError.NotFound)
        {
            // Läuft das Modul nicht, kommt dieselbe Antwort. Dann scheitert auch das hier.
            await toolbox.ListSnippetsAsync(1, 1, ct);
            throw new ActionException(T($"The snippet no longer exists."));
        }
    }, ct);

    /// <summary>Dasselbe noch einmal, ohne dass sich dazwischen etwas getan hat, ist nur ein Abruf.</summary>
    /// <param name="id">null für das neueste.</param>
    private async Task<Notice> FetchAsync(Guid? id, Func<ToolboxClient, Task<string>> load, CancellationToken ct)
    {
        var sends = _sends;
        var turn = _turn.WaitAsync(ct);
        ClipboardState state;
        try
        {
            state = await UseClipboardAsync(StateAsync);
        }
        catch (ActionException ex)
        {
            GiveBack(turn);
            return new Notice(NotFetched, ex.Message, IsError: true);
        }
        // Kam während des Lesens ein Senden dazu, gehört dieser Abruf davor und spätere gehören dahinter.
        var isLatest = _sends == sends;
        if (isLatest && _lastFetch is { } last && last.Id == id && last.Replaces == state)
        {
            GiveBack(turn);
            return await last.Task;
        }

        var fetch = new PendingFetch { Id = id, Replaces = state };
        _fetches.Add(fetch);
        if (isLatest)
            _lastFetch = fetch;
        fetch.Task = ReplaceClipboardAsync(fetch, turn, load);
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
        PendingFetch fetch, Task turn, Func<ToolboxClient, Task<string>> load)
        => RunAsync(NotFetched, turn, async toolbox =>
        {
            var content = await load(toolbox);
            if (await UseClipboardAsync(StateAsync) != fetch.Replaces)
                throw new ActionException(T($"The clipboard has changed in the meantime and stays as it is."));
            var state = await UseClipboardAsync(async () =>
            {
                await clipboard.SetTextAsync(content);
                return clipboard.ChangeCount is { } count ? new ClipboardState(count, null) : new(null, content);
            });
            // Für wartende Abrufe zählt das nicht als Änderung durch den Nutzer.
            foreach (var waiting in _fetches)
                waiting.Replaces = state;
            return new Notice(T($"Copied to the clipboard"), SingleLine.Of(content, ExcerptLength), IsError: false);
        });

    // Gelesen wird nur, wenn das System nicht mitzählt: macOS kann beim Lesen erst den Nutzer fragen.
    private async Task<ClipboardState> StateAsync()
        => clipboard.ChangeCount is { } count ? new(count, null) : new(null, await clipboard.GetTextAsync());

    private async Task<string> ReadTextAsync()
    {
        var text = await UseClipboardAsync(clipboard.GetTextAsync);
        if (string.IsNullOrEmpty(text))
            throw new ActionException(T($"There is no text in the clipboard."));
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
            throw new ActionException(T($"The text is larger than 1 MiB."));
        return text;
    }

    /// <summary>Gibt einen Platz in der Reihe zurück, sobald er dran wäre. Ein abgebrochener hatte nie einen.</summary>
    private void GiveBack(Task turn) => turn.ContinueWith(
        _ => _turn.Release(), CancellationToken.None,
        TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <param name="turn">Der Platz in der Reihe; wird hier am Ende frei.</param>
    private async Task<Notice> RunAsync(string failure, Task turn, Func<ToolboxClient, Task<Notice>> action)
    {
        await turn;
        try
        {
            return toolbox() is { } client
                ? await action(client)
                : throw new ActionException(T($"The app is not connected to Toolbox yet."));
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

    private static async Task<TResult> UseClipboardAsync<TResult>(Func<Task<TResult>> use)
    {
        try
        {
            return await use();
        }
        catch (Exception ex)
        {
            // Je nach System kommt etwas anderes, meist weil eine andere App sie gerade benutzt.
            throw new ActionException(T($"The clipboard is not available right now."), ex);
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
