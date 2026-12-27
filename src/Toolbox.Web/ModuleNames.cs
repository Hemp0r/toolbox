namespace Toolbox.Web;

public static class ModuleNames
{
    /// <summary>Wie ein Modul ohne Paket auf der Webseite heißt: wie sein Bereich, sonst seine ID mit großem Anfangsbuchstaben.</summary>
    public static string Title(string id)
        => Areas.All.FirstOrDefault(area => area.Module == id)?.Title ?? char.ToUpperInvariant(id[0]) + id[1..];

    /// <summary>Installierte Module haben einen Namen. Er stammt vom Autor.</summary>
    public static string Title(this Client.ModuleInfo module) => module.Name ?? Title(module.Id);
}
