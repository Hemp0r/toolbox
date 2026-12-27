namespace Toolbox.Web;

public sealed partial record Area
{
    /// <summary>So heißt der Bereich in der Leiste. Steht hier, weil der Kern Areas.cs mitbenutzt und keine Titel braucht.</summary>
    public string Title => Path switch
    {
        "dateien" => T($"Files"),
        "bilder" => T($"Pictures"),
        "dokumente" => T($"Documents"),
        "teilen" => T($"Share"),
        "generatoren" => T($"Generators"),
        "tokens" => T($"Tokens"),
        "module" => T($"Modules"),
        _ => throw new InvalidOperationException($"The area \"{Path}\" has no title."),
    };
}
