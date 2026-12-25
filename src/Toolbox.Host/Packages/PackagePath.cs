namespace Toolbox.Host.Packages;

/// <summary>Pfade in einem Paket, immer mit "/" und ohne einen Weg nach draußen.</summary>
internal static class PackagePath
{
    // Darunter liefert der Kern später das eigene SDK aus.
    private const string Reserved = "_toolbox";

    public static bool IsValid(string path)
        => path.Length is > 0 and <= 400
            && !path.Any(c => char.IsControl(c) || c is '\\' or ':')
            && path.Split('/').All(part => part is not ("" or "." or "..")
                && !part.Equals(Reserved, StringComparison.OrdinalIgnoreCase));
}
