namespace Toolbox.Host.Packages;

/// <summary>Ein Paket geht so nicht. Den Text sieht der Admin.</summary>
public sealed class PackageException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Unter der Adresse liegt nichts.</summary>
    public bool NotFound { get; init; }
}
