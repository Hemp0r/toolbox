using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Die offene Webseite eines Moduls. Sie lebt genau so lange wie ihr iframe.</summary>
public sealed class OpenFrame(string id, ModulePage page, string path)
{
    public string Id { get; } = id;
    public ModulePage Page { get; } = page;

    /// <summary>Die offene Unterseite mit Abfrage.</summary>
    public string Path { get; internal set; } = path;

    public bool Visible { get; internal set; } = true;

    /// <summary>Hier läuft noch etwas, etwa ein Upload. So bleibt sie offen, auch wenn der Nutzer woanders ist.</summary>
    public bool Busy { get; internal set; }

    /// <summary>Als wievielte sie verschwand. Die kleinste Zahl ist am längsten unsichtbar.</summary>
    internal int HiddenAs { get; set; }
}

/// <summary>
/// Welche Modulseiten offen sind. Gezeichnet werden sie im Layout und nicht auf ihrer Seite, denn ein iframe lädt neu, sobald er im
/// Dokument woanders hinkommt.
/// </summary>
public sealed class OpenFrames : IPageState, IDisposable
{
    /// <summary>So viele dürfen unsichtbar weiterarbeiten.</summary>
    public const int MaxHidden = 3;

    private readonly List<OpenFrame> _all = [];
    private readonly Rights _rights;
    private readonly Session _session;
    private int _hidden;

    public OpenFrames(Rights rights, Session session)
    {
        (_rights, _session) = (rights, session);
        rights.Changed += OnRightsChanged;
    }

    public event Action? Changed;

    /// <summary>In der Reihenfolge, in der sie aufgingen. Sie darf sich nicht ändern, sonst lüden die iframes neu.</summary>
    public IReadOnlyList<OpenFrame> All => _all;

    public OpenFrame? Find(string moduleId) => _all.Find(frame => frame.Id == moduleId);

    /// <summary>Öffnet die Seite, holt sie zurück oder wechselt in der offenen zu dieser Unterseite.</summary>
    /// <param name="page">Was die Toolbox gerade dazu sagt. Eine Seite für jemand anderen kommt nicht zurück, sondern wird geschlossen.</param>
    public void Show(string moduleId, ModulePage page, string path)
    {
        _all.RemoveAll(frame => frame.Page.UserId != page.UserId);
        Leave(frame => frame.Id != moduleId);
        if (Find(moduleId) is { } open)
            (open.Path, open.Visible) = (path, true);
        else
            _all.Add(new(moduleId, page, path));
        Changed?.Invoke();
    }

    /// <summary>Der Nutzer ist woanders. Schließt, was nicht beschäftigt ist.</summary>
    public void Hide()
    {
        if (Leave(_ => true))
            Changed?.Invoke();
    }

    public void SetBusy(string moduleId, bool busy)
    {
        if (Find(moduleId) is not { } frame)
            return;
        frame.Busy = busy;
        if (!busy && !frame.Visible)
            Close(moduleId);
    }

    public void Close(string moduleId) => Remove(frame => frame.Id == moduleId);

    public Task ClearAsync()
    {
        Remove(_ => true);
        return Task.CompletedTask;
    }

    public void Dispose() => _rights.Changed -= OnRightsChanged;

    // In einem anderen Fenster hat sich jemand anderes angemeldet: Von der alten Seite darf nichts stehen bleiben. Ob es das Modul noch
    // gibt, fragt bei der sichtbaren ihre Seite selbst nach.
    private void OnRightsChanged() => Remove(frame => _rights.Me is { } me
        && (me.Id != frame.Page.UserId || !frame.Visible && _rights.Find(frame.Id) is not { HasPage: true }));

    /// <returns>Ob sich etwas geändert hat.</returns>
    private bool Leave(Predicate<OpenFrame> which)
    {
        var left = _all.FindAll(frame => frame.Visible && which(frame));
        foreach (var frame in left)
        {
            if (frame.Busy)
                (frame.Visible, frame.HiddenAs) = (false, ++_hidden);
            else
                _all.Remove(frame);
        }
        var hidden = _all.Where(frame => !frame.Visible).OrderBy(frame => frame.HiddenAs).ToList();
        foreach (var frame in hidden.SkipLast(MaxHidden))
        {
            _all.Remove(frame);
            _session.Announce(T($"“{frame.Page.Name}” was still working in the background and has been closed. At most {MaxHidden} modules can do that at a time."));
        }
        return left.Count > 0;
    }

    private void Remove(Predicate<OpenFrame> which)
    {
        if (_all.RemoveAll(which) > 0)
            Changed?.Invoke();
    }
}
