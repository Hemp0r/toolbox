using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Die offene Webseite eines Moduls. Sie lebt genau so lange wie ihr iframe.</summary>
public sealed class OpenFrame(string id, ModulePage page, string path)
{
    public string Id { get; } = id;
    public ModulePage Page { get; } = page;

    /// <summary>Die offene Unterseite mit Abfrage.</summary>
    public string Path { get; internal set; } = path;
}

/// <summary>
/// Welche Modulseiten offen sind. Gezeichnet werden sie im Layout und nicht auf ihrer Seite, denn ein iframe lädt neu, sobald er im
/// Dokument woanders hinkommt.
/// </summary>
public sealed class OpenFrames : IPageState, IDisposable
{
    private readonly List<OpenFrame> _all = [];
    private readonly Rights _rights;

    public OpenFrames(Rights rights)
    {
        _rights = rights;
        rights.Changed += OnRightsChanged;
    }

    public event Action? Changed;

    /// <summary>In der Reihenfolge, in der sie aufgingen. Sie darf sich nicht ändern, sonst lüden die iframes neu.</summary>
    public IReadOnlyList<OpenFrame> All => _all;

    public OpenFrame? Find(string moduleId) => _all.Find(frame => frame.Id == moduleId);

    /// <summary>Öffnet die Seite oder wechselt in der offenen zu dieser Unterseite.</summary>
    /// <param name="page">Was die Toolbox gerade dazu sagt.</param>
    public void Show(string moduleId, ModulePage page, string path)
    {
        _all.RemoveAll(frame => frame.Id != moduleId || frame.Page.UserId != page.UserId);
        if (Find(moduleId) is { } open)
            open.Path = path;
        else
            _all.Add(new(moduleId, page, path));
        Changed?.Invoke();
    }

    /// <summary>Der Nutzer ist woanders.</summary>
    public void Hide() => Remove(_ => true);

    public void Close(string moduleId) => Remove(frame => frame.Id == moduleId);

    public Task ClearAsync()
    {
        Remove(_ => true);
        return Task.CompletedTask;
    }

    public void Dispose() => _rights.Changed -= OnRightsChanged;

    // In einem anderen Fenster hat sich jemand anderes angemeldet: Von der alten Seite darf nichts stehen bleiben.
    private void OnRightsChanged() => Remove(frame => _rights.Me is { } me && me.Id != frame.Page.UserId);

    private void Remove(Predicate<OpenFrame> which)
    {
        if (_all.RemoveAll(which) > 0)
            Changed?.Invoke();
    }
}
