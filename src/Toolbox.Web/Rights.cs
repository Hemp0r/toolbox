using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>
/// Was die Webseite diesem Nutzer zeigt. Nur Bequemlichkeit: Durchsetzen tut es der Kern bei jeder Anfrage.
/// </summary>
public sealed class Rights(ToolboxClient toolbox)
{
    private HashSet<string> _modules = [];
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
            _modules = [.. (await modules).Select(m => m.Id)];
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
        => area.AdminOnly ? Me is { Admin: true } : !Loaded || area.Module is null || _modules.Contains(area.Module);

    public void Clear()
    {
        _load++;
        Me = null;
        _modules = [];
    }
}
