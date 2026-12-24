using System.Collections.ObjectModel;
using Toolbox.Client;
using Toolbox.Desktop.Services;
using Toolbox.Web;

namespace Toolbox.Desktop.ViewModels;

public sealed class SnippetItem(Guid id, string text, string when) : ViewModel
{
    public Guid Id { get; } = id;
    public string Text { get; } = text;
    public string When { get; } = when;

    /// <summary>Liegt gerade in der Zwischenablage.</summary>
    public bool IsCopied { get; set => Set(ref field, value); }
}

/// <summary>Das Fenster am Symbol: senden, holen und die letzten Snippets.</summary>
public sealed class PanelViewModel(
    Connection connection, Actions actions, Shortcuts shortcuts, TimeProvider time, Action<Notice> notify,
    CancellationToken stopping) : ViewModel
{
    private const int ItemCount = 5;
    private const int MaxTextLength = 100;

    private int _loads;

    public string? SendKey { get; } = shortcuts.Send;
    public string? LatestKey { get; } = shortcuts.Latest;
    public ObservableCollection<SnippetItem> Items { get; } = [];

    /// <summary>Steht anstelle der Liste, zum Beispiel warum sie fehlt.</summary>
    public string? Status { get; private set => Set(ref field, value); }

    /// <summary>Die Toolbox nimmt das Token nicht mehr an.</summary>
    public bool NeedsSignIn { get; private set => Set(ref field, value); }

    public Task SendAsync() => RunAsync(actions.SendAsync(stopping));

    public Task FetchLatestAsync() => RunAsync(actions.FetchLatestAsync(stopping));

    public async Task CopyAsync(SnippetItem item)
    {
        var notice = await actions.FetchAsync(item.Id, stopping);
        notify(notice);
        if (!notice.IsError)
            MarkCopied(item.Id);
    }

    /// <param name="latestCopied">Das neueste liegt gerade in der Zwischenablage.</param>
    public async Task LoadAsync(bool latestCopied = false)
    {
        if (connection.Toolbox is not { } toolbox)
            return;
        var load = ++_loads;
        if (Items.Count == 0)
            Status = "Wird geladen …";
        try
        {
            var page = await toolbox.ListSnippetsAsync(1, ItemCount, stopping);
            if (load != _loads)
                return;
            var now = time.GetLocalNow();
            Items.Clear();
            foreach (var snippet in page.Items)
            {
                var ago = RelativeTime.Ago(snippet.CreatedAt, now);
                Items.Add(new SnippetItem(
                    snippet.Id,
                    SingleLine.Of(snippet.Preview, MaxTextLength),
                    snippet.Title is { } title ? $"{SingleLine.Of(title, MaxTextLength)}, {ago}" : ago));
            }
            Status = Items.Count == 0 ? "Noch keine Snippets." : null;
            NeedsSignIn = false;
            if (latestCopied && Items.Count > 0)
                MarkCopied(Items[0].Id);
        }
        catch (ToolboxException ex) when (load == _loads)
        {
            Items.Clear();
            Status = Explanation.Of(ex);
            NeedsSignIn = ex.Error == ToolboxError.NotSignedIn;
        }
        catch (ToolboxException)
        {
            // Ein späteres Laden sagt, was gilt.
        }
    }

    private async Task RunAsync(Task<Notice> action)
    {
        var notice = await action;
        notify(notice);
        if (!notice.IsError)
            await LoadAsync(latestCopied: true);
    }

    private void MarkCopied(Guid id)
    {
        foreach (var item in Items)
            item.IsCopied = item.Id == id;
    }
}
