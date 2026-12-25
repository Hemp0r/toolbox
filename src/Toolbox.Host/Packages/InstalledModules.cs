namespace Toolbox.Host.Packages;

public enum PackageSource
{
    /// <summary>Kam mit dem Image und ist so vertrauenswürdig wie der Kern.</summary>
    Image,
    Upload,
}

/// <summary>Ein Modul, das als Paket installiert ist und im eigenen Prozess läuft.</summary>
/// <param name="Folder">Enthält state.json, packages und data.</param>
/// <param name="TempFolder">Für Socket und Zwischendateien, bei jedem Start leer.</param>
/// <param name="Manifest">null, wenn es sich nicht lesen ließ; dann steht der Grund in <paramref name="Error"/>.</param>
public sealed record InstalledModule(
    string Id, string Folder, string TempFolder, ModuleManifest? Manifest, PackageSource Source, string? Error)
{
    /// <summary>Für das Modul nur lesbar.</summary>
    public string PackageFolder => Path.Combine(Folder, "packages", Version);

    /// <summary>Was das Modul über sich sagt, vom Kern aufgehoben, damit er es dafür nicht wecken muss.</summary>
    public string DescriptionFile => Path.Combine(Folder, "packages", $"{Version}.json");

    public string DataFolder => Path.Combine(Folder, "data");

    public string Socket => Path.Combine(TempFolder, "module.sock");

    /// <summary>Wie das Modul für Nutzer heißt.</summary>
    public string Name => Manifest?.Name ?? Id;

    private string Version => (Manifest ?? throw new InvalidOperationException($"Das Modul \"{Id}\" kann nicht laufen."))
        .Version.ToString();
}
