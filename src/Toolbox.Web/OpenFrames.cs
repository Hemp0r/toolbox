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

/// <summary>Warum die Toolbox eine Seite geschlossen hat, die noch arbeitete. Steht da, bis der Nutzer es wegklickt.</summary>
public sealed class FrameNotice(string text, Guid userId)
{
    public string Text { get; } = text;
    internal Guid UserId { get; } = userId;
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
    private readonly List<FrameNotice> _notices = [];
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

    public IReadOnlyList<FrameNotice> Notices => _notices;

    public OpenFrame? Find(string moduleId) => _all.Find(frame => frame.Id == moduleId);

    /// <summary>Öffnet die Seite, holt sie zurück oder wechselt in der offenen zu dieser Unterseite.</summary>
    /// <param name="page">Was die Toolbox gerade dazu sagt. Eine Seite für jemand anderen kommt nicht zurück, sondern wird geschlossen.</param>
    public void Show(string moduleId, ModulePage page, string path)
    {
        _all.RemoveAll(frame => frame.Page.UserId != page.UserId);
        _notices.RemoveAll(notice => notice.UserId != page.UserId);
        if (Find(moduleId) is { } open)
            (open.Path, open.Visible) = (path, true);
        else
            _all.Add(new(moduleId, page, path));
        // Erst danach, sonst zählte die Seite, zu der er gerade zurückkommt, noch als unsichtbar.
        Leave(moduleId);
        Changed?.Invoke();
    }

    /// <summary>Der Nutzer ist woanders. Schließt, was nicht beschäftigt ist.</summary>
    /// <param name="except">Dorthin ist er unterwegs. Diese Seite bleibt, auch wenn sie am längsten unsichtbar ist.</param>
    public void Hide(string? except = null)
    {
        if (Leave(except))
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

    /// <summary>Eine unsichtbare Seite hat sich die Tastatur geholt. Sie läse mit, was der Nutzer woanders tippt.</summary>
    public void CloseForGrabbing(string moduleId)
    {
        if (Find(moduleId) is not { } frame)
            return;
        _all.Remove(frame);
        Tell(frame, T($"“{frame.Page.Name}” tried to take over the keyboard in the background and has been closed. Single keystrokes may have reached it."));
        Changed?.Invoke();
    }

    public void Dismiss(FrameNotice notice)
    {
        if (_notices.Remove(notice))
            Changed?.Invoke();
    }

    public Task ClearAsync()
    {
        _notices.Clear();
        Remove(_ => true);
        return Task.CompletedTask;
    }

    public void Dispose() => _rights.Changed -= OnRightsChanged;

    // In einem anderen Fenster hat sich jemand anderes angemeldet: Von der alten Seite darf nichts stehen bleiben. Ob es das Modul noch
    // gibt, fragt bei der sichtbaren ihre Seite selbst nach.
    private void OnRightsChanged()
    {
        if (_rights.Me is not { } me)
            return;
        var gone = _notices.RemoveAll(notice => notice.UserId != me.Id)
            + _all.RemoveAll(frame => me.Id != frame.Page.UserId || !frame.Visible && _rights.Find(frame.Id) is not { HasPage: true });
        if (gone > 0)
            Changed?.Invoke();
    }

    /// <returns>Ob sich etwas geändert hat.</returns>
    private bool Leave(string? except)
    {
        var left = _all.FindAll(frame => frame.Visible && frame.Id != except);
        foreach (var frame in left)
        {
            if (frame.Busy)
                (frame.Visible, frame.HiddenAs) = (false, ++_hidden);
            else
                _all.Remove(frame);
        }
        var tooMany = _all.Where(frame => !frame.Visible && frame.Id != except).OrderBy(frame => frame.HiddenAs).SkipLast(MaxHidden).ToList();
        foreach (var frame in tooMany)
        {
            _all.Remove(frame);
            Tell(frame, T($"“{frame.Page.Name}” was still working in the background and has been closed. At most {MaxHidden} modules can do that at a time."));
        }
        return left.Count + tooMany.Count > 0;
    }

    // Vorgelesen wird es über das Layout, zu sehen ist es in FrameNotices.
    private void Tell(OpenFrame frame, string text)
    {
        _notices.Add(new(text, frame.Page.UserId));
        _session.Announce(text);
    }

    private void Remove(Predicate<OpenFrame> which)
    {
        if (_all.RemoveAll(which) > 0)
            Changed?.Invoke();
    }
}
