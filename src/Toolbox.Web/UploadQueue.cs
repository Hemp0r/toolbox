using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Components;

namespace Toolbox.Web;

public enum UploadState
{
    Waiting,
    Uploading,
    Failed,
}

/// <summary>Eine Datei auf dem Weg zum Server; ihr Inhalt liegt in wwwroot/files.js.</summary>
public sealed class UploadItem(int id, string name, long size)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public long Size { get; } = size;
    public UploadState State { get; set; }
    public string? Error { get; set; }

    /// <summary>So viele Bytes sind sicher auf dem Server.</summary>
    public long Received { get; set; }

    /// <summary>Wie <see cref="Received"/>, aber mit dem Teil, der gerade unterwegs ist.</summary>
    public long Sent { get; set; }

    /// <summary>Die Id auf dem Server, sobald die Datei dort angemeldet ist.</summary>
    public Guid? FileId { get; set; }

    internal CancellationTokenSource Removed { get; } = new();
}

/// <param name="Status">Der HTTP-Status; 0 ohne Antwort, -1 nach einem Abbruch, -2 wenn die Datei nicht lesbar ist.</param>
public sealed record PartResult(int Status, string? Detail);

/// <summary>
/// Lädt Dateien nacheinander in Teilen hoch und macht nach einer Störung dort weiter, wo der Server steht.
/// Hier statt auf der Seite, damit Uploads einen Wechsel zu einer anderen Seite überstehen.
/// </summary>
public sealed class UploadQueue(IJSRuntime js, ToolboxClient toolbox, TimeProvider time) : IPageState, IDisposable
{
    /// <summary>Passt durch die 32 MB in unserer nginx-Anleitung und durch die 100 MB bei Cloudflare.</summary>
    public const int PartBytes = 20_000_000;

    private const int MaxRetries = 5;

    private readonly List<UploadItem> _items = [];
    private DotNetObjectReference<UploadQueue>? _self;
    private UploadItem? _current;
    private bool _running;

    public event Action? Changed;

    /// <summary>Eine Datei ist fertig und nicht mehr in <see cref="Items"/>.</summary>
    public event Action<UploadItem>? Completed;

    public IReadOnlyList<UploadItem> Items => _items;

    private DotNetObjectReference<UploadQueue> Self => _self ??= DotNetObjectReference.Create(this);

    public void Dispose() => _self?.Dispose();

    /// <returns>false, wenn der Browser es nicht zulässt.</returns>
    public Task<bool> AttachAsync(ElementReference zone, ElementReference input, ElementReference button)
        => CallAsync("attach", zone, input, button, Self);

    /// <summary>Beendet nur die Auswahl, die Uploads laufen weiter.</summary>
    public Task DetachAsync() => CallAsync("detach");

    [JSInvokable]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(PickedFile))]
    public Task AddAsync(PickedFile[] files)
    {
        _items.AddRange(files.Select(file => new UploadItem(file.Id, file.Name, file.Size)));
        return RunAsync();
    }

    [JSInvokable]
    public Task ProgressAsync(int id, long sent)
    {
        // Eine verspätete Meldung darf den Balken nicht zurücksetzen.
        if (_current is { } item && item.Id == id && sent > item.Sent)
        {
            item.Sent = Math.Min(sent, item.Size);
            Changed?.Invoke();
        }
        return Task.CompletedTask;
    }

    public Task RetryAsync(UploadItem item)
    {
        (item.State, item.Error) = (UploadState.Waiting, null);
        return RunAsync();
    }

    /// <summary>Bricht den Upload ab und löscht, was davon schon auf dem Server ist.</summary>
    public async Task RemoveAsync(UploadItem item)
    {
        if (!_items.Remove(item))
            return;
        await item.Removed.CancelAsync();
        Changed?.Invoke();
        await CallAsync("remove", item.Id);
        // Den laufenden räumt der Durchgang selbst auf, sobald die letzte Anfrage beendet ist.
        if (item != _current)
            await DiscardAsync(item);
    }

    public async Task ClearAsync()
    {
        foreach (var item in _items.ToList())
            await RemoveAsync(item);
    }

    private async Task RunAsync()
    {
        Changed?.Invoke();
        if (_running)
            return;

        _running = true;
        try
        {
            while (_items.Find(i => i.State == UploadState.Waiting) is { } next)
            {
                _current = next;
                next.State = UploadState.Uploading;
                Changed?.Invoke();
                var goOn = await UploadAsync(next);
                _current = null;
                // Nicht an "_items" erkennen: dort fehlen auch die fertigen.
                if (next.Removed.IsCancellationRequested)
                    await DiscardAsync(next);
                Changed?.Invoke();
                if (!goOn)
                    break;
            }
        }
        finally
        {
            _current = null;
            _running = false;
        }
    }

    /// <returns>false, wenn auch die nächste Datei nicht ginge.</returns>
    private async Task<bool> UploadAsync(UploadItem item)
    {
        var ct = item.Removed.Token;
        try
        {
            if (item.FileId is null)
            {
                // Ohne "ct": sonst entstünde nach einem Abbruch eine Datei, von der hier niemand weiß.
                var created = await toolbox.CreateFileAsync(item.Name, item.Size, CancellationToken.None);
                (item.FileId, item.Received, item.Sent) = (created.Id, 0, 0);
            }
            else
            {
                await SynchronizeAsync(item, ct);
            }

            for (var failures = 0; item.Received < item.Size;)
            {
                ct.ThrowIfCancellationRequested();
                var length = Math.Min(PartBytes, item.Size - item.Received);
                var result = await SendAsync(item, length);
                ct.ThrowIfCancellationRequested();
                if (result.Status == 200)
                {
                    item.Received += length;
                    item.Sent = item.Received;
                    failures = 0;
                    Changed?.Invoke();
                    continue;
                }
                // 409: Der Teil ist schon da, nur die Antwort ging verloren, oder der Server schreibt noch daran.
                // 404: Die Datei ist dort weg; das klärt die Nachfrage unten.
                if (!IsTemporary(result.Status) && result.Status is not (404 or 409))
                    return Fail(item, result);

                while (true)
                {
                    if (++failures > MaxRetries)
                        return Fail(item, result);
                    await Task.Delay(TimeSpan.FromSeconds(1 << (failures - 1)), time, ct);
                    try
                    {
                        await SynchronizeAsync(item, ct);
                        break;
                    }
                    catch (ToolboxException ex) when (ex.Error == ToolboxError.Unreachable)
                    {
                        // Noch immer gestört.
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
        }
        catch (ToolboxException ex) when (ex.Error == ToolboxError.NotSignedIn)
        {
            return Fail(item, new PartResult(401, null));
        }
        catch (ToolboxException ex)
        {
            var message = ex.Message;
            if (ex.Error == ToolboxError.NotFound)
            {
                // Bei einem abgeschalteten Modul liegt dort noch alles. Sonst hat der Server den angefangenen Upload
                // nicht mehr, und ein neuer Versuch beginnt von vorn.
                if (await IsModuleActiveAsync())
                    (item.FileId, item.Received, item.Sent) = (null, 0, 0);
                else
                    message = "Das Modul „dateien“ ist nicht verfügbar. "
                        + "Sobald es wieder da ist, geht es mit „Erneut versuchen“ weiter.";
            }
            (item.State, item.Error) = (UploadState.Failed, message);
            return true;
        }

        if (_items.Remove(item))
        {
            await CallAsync("remove", item.Id);
            Completed?.Invoke(item);
        }
        return true;
    }

    /// <summary>Im Zweifel false: Ein neuer Versuch fragt ohnehin nach, was schon oben ist.</summary>
    private async Task<bool> IsModuleActiveAsync()
    {
        try
        {
            return await ModuleHint.LoadAsync(toolbox, "dateien") is { Active: true };
        }
        catch (ToolboxException)
        {
            return false;
        }
    }

    private async Task SynchronizeAsync(UploadItem item, CancellationToken ct)
    {
        item.Received = (await toolbox.GetFileAsync(item.FileId!.Value, ct)).Received;
        item.Sent = item.Received;
        Changed?.Invoke();
    }

    private static bool Fail(UploadItem item, PartResult result)
    {
        item.State = UploadState.Failed;
        item.Error = result.Status switch
        {
            401 => "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier auf "
                + "„Erneut versuchen“. Es geht an derselben Stelle weiter.",
            -2 => "Die Datei lässt sich nicht lesen. Ist es ein Ordner, oder wurde sie inzwischen geändert?",
            _ when result.Detail is { } detail => detail,
            413 => "Der Reverse Proxy lässt keine Teile von 20 MB durch (client_max_body_size).",
            _ when IsTemporary(result.Status) => "Die Toolbox ist gerade nicht erreichbar.",
            _ => $"Unerwartete Antwort (Status {result.Status}).",
        };
        return result.Status != 401;
    }

    // Keine Antwort, oder nginx und Cloudflare erreichen die Toolbox nicht.
    private static bool IsTemporary(int status)
        => status is 0 or 408 or 429 or 502 or 503 or 504 or (>= 520 and <= 530);

    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(PartResult))]
    private async Task<PartResult> SendAsync(UploadItem item, long length)
    {
        try
        {
            return await js.InvokeAsync<PartResult>(
                "toolbox.files.send", item.Id, $"api/dateien/{item.FileId}/content?offset={item.Received}",
                item.Received, length, Self);
        }
        catch (JSException)
        {
            return new PartResult(0, null);
        }
    }

    private async Task DiscardAsync(UploadItem item)
    {
        if (item.FileId is not { } id)
            return;
        try
        {
            await toolbox.DeleteFileAsync(id, CancellationToken.None);
        }
        catch (ToolboxException)
        {
            // Dann räumt der Server nach 24 Stunden auf.
        }
    }

    private async Task<bool> CallAsync(string function, params object?[] args)
    {
        try
        {
            await js.InvokeVoidAsync($"toolbox.files.{function}", args);
            return true;
        }
        catch (JSException)
        {
            // Betrifft nur den Browser; die Liste stimmt trotzdem.
            return false;
        }
    }
}
