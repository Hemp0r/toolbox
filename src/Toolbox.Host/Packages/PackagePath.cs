using System.Text;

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
                // Länger darf ein Name unter Linux nicht sein.
                && Encoding.UTF8.GetByteCount(part) <= 255
                && !part.Equals(Reserved, StringComparison.OrdinalIgnoreCase));
}
