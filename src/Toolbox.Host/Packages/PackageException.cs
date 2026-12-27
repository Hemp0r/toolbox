namespace Toolbox.Host.Packages;

/// <summary>Ein Paket geht so nicht. Den Text sieht der Admin.</summary>
public sealed class PackageException(Text explanation, Exception? inner = null) : Exception(null, inner), IExplained
{
    public Text Explanation => explanation;

    public override string Message => explanation.ToString();

    /// <summary>Der Text sagt schon, um welche Datei es geht.</summary>
    public bool NamesFile { get; init; }

    /// <summary>Unter der Adresse liegt nichts.</summary>
    public bool NotFound { get; init; }

    /// <summary>Diese Adresse liegt im Heimnetz, und dorthin durfte die Anfrage nicht.</summary>
    public Uri? AtHome { get; init; }
}
