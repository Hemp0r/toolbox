namespace Toolbox.Web;

/// <summary>Wie Module auf der Webseite heißen. Eigene Module kennt sie nicht, dort steht die ID.</summary>
public static class ModuleNames
{
    public static string Title(string id) => id switch
    {
        "snippets" => "Snippets",
        "bilder" => "Bilder",
        "dateien" => "Dateien",
        _ => id,
    };
}
