namespace Toolbox.Web;

/// <param name="Path">Erster Teil der Adresse, leer für die Startseite.</param>
public sealed record Area(string Path, string Title);

/// <summary>
/// Die Bereiche der Webseite in der Reihenfolge der Leiste. Diese Datei wird auch in den Kern übersetzt, damit er
/// ihre Adressen ausliefert; sie darf deshalb nichts aus der Webseite benutzen.
/// </summary>
public static class Areas
{
    public static IReadOnlyList<Area> All { get; } =
    [
        new("", "Snippets"),
        new("dateien", "Dateien"),
        new("bilder", "Bilder"),
        new("dokumente", "Dokumente"),
        new("teilen", "Teilen"),
        new("generatoren", "Generatoren"),
        new("tokens", "Tokens"),
    ];
}
