namespace Toolbox.Abstractions;

/// <param name="Handler">
/// Wie bei einer Route: Dienste und CancellationToken kommen vom Kern, alles andere vom Agenten.
/// </param>
/// <param name="Writes">Ändert etwas; Agenten mit Leserecht sehen es nicht.</param>
/// <param name="Destructive">Etwas geht dabei verloren. Viele Agenten fragen dann erst nach.</param>
public sealed record ModuleTool(string Name, string Description, Delegate Handler, bool Writes, bool Destructive);

/// <summary>
/// Sammelt die Werkzeuge, die ein Modul in den MCP-Server des Kerns einhängt. Um Adresse, Zugang, Rechte und
/// Fehlertexte kümmert sich der Kern. Namen beginnen mit der Modul-ID, z. B.
/// "snippets_list". Parameter beschreibt <see cref="System.ComponentModel.DescriptionAttribute"/>, Fehler für den
/// Agenten sind eine <see cref="RejectedException"/>.
/// </summary>
public sealed class ModuleTools
{
    private readonly List<ModuleTool> _all = [];

    public IReadOnlyList<ModuleTool> All => _all;

    /// <summary>Ein Werkzeug, das nichts ändert.</summary>
    public void Read(string name, string description, Delegate handler)
        => _all.Add(new ModuleTool(name, description, handler, Writes: false, Destructive: false));

    /// <summary>Ein Werkzeug, das etwas ändert.</summary>
    public void Write(string name, string description, Delegate handler, bool destructive = false)
        => _all.Add(new ModuleTool(name, description, handler, Writes: true, destructive));
}
