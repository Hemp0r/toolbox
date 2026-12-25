namespace Toolbox.Web;

public static class ModuleNames
{
    /// <summary>Wie ein Modul auf der Webseite heißt: seine ID mit großem Anfangsbuchstaben.</summary>
    public static string Title(string id) => char.ToUpperInvariant(id[0]) + id[1..];
}
