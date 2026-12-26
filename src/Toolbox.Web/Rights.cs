using System.Globalization;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>
/// Was die Webseite diesem Nutzer zeigt. Nur Bequemlichkeit: Durchsetzen tut es der Kern bei jeder Anfrage.
/// </summary>
public sealed class Rights(ToolboxClient toolbox)
{
    private IReadOnlyList<ModuleInfo> _modules = [];
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de");
    private int _load;

    /// <summary>null, solange nichts geladen ist.</summary>
    public Me? Me { get; private set; }

    public bool Loaded => Me is not null;

    public event Action? Changed;

    /// <summary>Ein Fehler lässt alles, wie es war. Was nicht stimmt, meldet schon die Seite selbst.</summary>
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
        }
        catch (ToolboxException)
        {
            return;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Fehlerhafte Module bleiben sichtbar, denn ihre Seite sagt, was los ist. Solange nichts geladen ist, ist alles
    /// sichtbar außer dem, was nur Admins angeht.
    /// </summary>
    public bool Shows(Area area)
        => area.AdminOnly ? Me is { Admin: true } : !Loaded || area.Module is null || Find(area.Module) is not null;

    /// <summary>null, wenn die Toolbox es diesem Nutzer nicht nennt.</summary>
    public ModuleInfo? Find(string id) => _modules.FirstOrDefault(m => m.Id == id);

    /// <summary>Die Module mit eigener Webseite, nach Namen.</summary>
    public IEnumerable<ModuleInfo> Pages => _modules.Where(m => m.HasPage)
        .OrderBy(m => m.Title(), StringComparer.Create(German, ignoreCase: true));

    public void Clear()
    {
        _load++;
        Me = null;
        _modules = [];
    }
}
