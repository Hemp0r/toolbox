namespace Toolbox.Web;

/// <param name="Path">Erster Teil der Adresse.</param>
/// <param name="Module">Die ID des Moduls dahinter; null, wenn der Bereich keines braucht.</param>
/// <param name="Below">Gehört nicht zu den Werkzeugen, sondern unten zum Abmelden.</param>
public sealed record Area(string Path, string Title, string? Module = null, bool AdminOnly = false, bool Below = false);

/// <summary>
/// Die Bereiche der Webseite in der Reihenfolge der Leiste. Diese Datei wird auch in den Kern übersetzt, damit er
/// ihre Adressen ausliefert; sie darf deshalb nichts aus der Webseite benutzen.
/// </summary>
public static class Areas
{
    public static IReadOnlyList<Area> All { get; } =
    [
        new("dateien", "Dateien", "dateien"),
        new("bilder", "Bilder", "bilder"),
        new("dokumente", "Dokumente", "dokumente"),
        new("teilen", "Teilen"),
        new("generatoren", "Generatoren"),
        new("tokens", "Tokens", Below: true),
        new("module", "Module", AdminOnly: true, Below: true),
    ];
}
