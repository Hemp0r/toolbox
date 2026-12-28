namespace Toolbox.Web;

/// <param name="Path">Die Adresse, ohne Schrägstrich am Anfang, denn Links gelten ab der Basisadresse.</param>
public sealed partial record Area(string Path, bool AdminOnly = false);

/// <summary>
/// Die Seiten der Toolbox selbst, in der Leiste unten beim Abmelden. Alles andere darin sind Module. Diese Datei wird auch
/// in den Kern übersetzt, damit er ihre Adressen ausliefert; sie darf deshalb nichts aus der Webseite benutzen.
/// </summary>
public static class Areas
{
    public static IReadOnlyList<Area> All { get; } = [new("tokens"), new("module", AdminOnly: true)];

    /// <summary>Der Bereich zu einer Adresse ab der Basisadresse; null außerhalb aller Bereiche.</summary>
    public static Area? At(string relativePath)
        => All.FirstOrDefault(area => area.Path.Equals(relativePath.Split('/', '?', '#')[0], StringComparison.OrdinalIgnoreCase));
}
