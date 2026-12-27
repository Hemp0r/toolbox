namespace Toolbox.Web;

/// <param name="Path">Erster Teil der Adresse.</param>
/// <param name="Module">Die ID des Moduls dahinter; null, wenn der Bereich keines braucht.</param>
/// <param name="Below">Gehört nicht zu den Werkzeugen, sondern unten zum Abmelden.</param>
public sealed partial record Area(string Path, string? Module = null, bool AdminOnly = false, bool Below = false);

/// <summary>
/// Die Bereiche der Webseite in der Reihenfolge der Leiste. Diese Datei wird auch in den Kern übersetzt, damit er
/// ihre Adressen ausliefert; sie darf deshalb nichts aus der Webseite benutzen.
/// </summary>
public static class Areas
{
    public static IReadOnlyList<Area> All { get; } =
    [
        new("dateien", "dateien"),
        new("bilder", "bilder"),
        new("dokumente", "dokumente"),
        new("teilen"),
        new("generatoren"),
        new("tokens", Below: true),
        new("module", AdminOnly: true, Below: true),
    ];
}
