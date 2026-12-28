using System.Globalization;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>
/// Was die Webseite diesem Nutzer zeigt. Nur Bequemlichkeit: Durchsetzen tut es der Kern bei jeder Anfrage.
/// </summary>
public sealed class Rights(ToolboxClient toolbox)
{
    private IReadOnlyList<ModuleInfo> _modules = [];
    private int _load;

    /// <param name="Title">Bei Modulen der Name vom Autor.</param>
    public sealed record Entry(string Address, string Title);

    /// <summary>null, solange nichts geladen ist.</summary>
    public Me? Me { get; private set; }

    public bool Loaded => Me is not null;

    /// <summary>Warum das letzte Laden gescheitert ist; null, wenn es geklappt hat.</summary>
    public ToolboxException? Error { get; private set; }

    /// <summary>Auch nach einem gescheiterten Laden.</summary>
    public event Action? Changed;

    /// <summary>Ein Fehler lässt alles, wie es war, und steht in <see cref="Error"/>.</summary>
    public async Task LoadAsync()
    {
        var load = ++_load;
        try
        {
            var me = toolbox.GetMeAsync(CancellationToken.None);
            var modules = toolbox.GetModulesAsync(CancellationToken.None);
            await Task.WhenAll(me, modules);
            // Ein späteres Laden weiß es besser, und nach dem Abmelden gilt es nicht mehr.
            if (load != _load)
                return;
            _modules = await modules;
            Me = await me;
            Error = null;
        }
        catch (ToolboxException ex)
        {
            if (load != _load)
                return;
            Error = ex;
        }

        Changed?.Invoke();
    }

    public bool Shows(Area area) => !area.AdminOnly || Me is { Admin: true };

    /// <summary>null, wenn die Toolbox es diesem Nutzer nicht nennt.</summary>
    public ModuleInfo? Find(string id) => _modules.FirstOrDefault(m => m.Id == id);

    /// <summary>Die Module mit eigener Webseite, nach Namen.</summary>
    public IEnumerable<ModuleInfo> Pages => _modules.Where(m => m.HasPage)
        .OrderBy(m => m.Title(), StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true));

    /// <summary>Die Module in der Leiste: Snippets, dann die übrigen nach Namen. Das erste ist die Startseite.</summary>
    public IEnumerable<Entry> Entries
        => Pages.OrderByDescending(m => m.Id == "snippets").Select(m => new Entry(ModuleFrames.AddressOf(m.Id), m.Title()));

    public void Clear()
    {
        _load++;
        Error = null;
        Me = null;
        _modules = [];
    }
}
