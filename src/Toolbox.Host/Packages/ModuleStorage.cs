using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

/// <summary>Wo installierte Module liegen und unter welchen Bedingungen sie laufen dürfen.</summary>
/// <param name="Root">Je Modul ein Ordner. Entsteht erst mit der ersten Installation.</param>
/// <param name="TempRoot">Darin bekommt jedes Modul seinen Ordner für Socket und Zwischendateien.</param>
/// <param name="Protection">Was der Server absperren kann.</param>
/// <param name="AllowUnprotected">Ob hochgeladene Module auch ohne Schutz der Dateien laufen dürfen.</param>
public sealed record ModuleStorage(string Root, string TempRoot, Protection Protection, bool AllowUnprotected)
{
    public string Root { get; } = Path.GetFullPath(Root);

    public string TempRoot { get; } = Path.GetFullPath(TempRoot);

    /// <summary>Hier entstehen Pakete, und hier verschwinden Module. Beim Start wird der Ordner geleert.</summary>
    public string Staging => StagingOf(Root);

    public string FolderOf(string moduleId) => Path.Combine(Root, moduleId);

    /// <summary>Ein neuer Weg im Nebenordner, noch ohne Datei oder Ordner.</summary>
    public string NewStagingPath()
    {
        Directory.CreateDirectory(Staging);
        return Path.Combine(Staging, Guid.NewGuid().ToString("n"));
    }

    // Auf derselben Platte wie die Module, denn nur dort ist Umbenennen ein einziger Schritt.
    internal static string StagingOf(string root) => Path.Combine(root, ".neu");
}
