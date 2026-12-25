using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Host.Packages;

/// <summary>Version des Vertrags zwischen Kern und Modul, siehe docs/modul-vertrag.md.</summary>
public readonly partial record struct ContractVersion(int Major, int Minor)
{
    /// <summary>Was dieser Kern kann.</summary>
    public static ContractVersion Current { get; } = new(1, 0);

    public static bool TryParse(string? text, out ContractVersion version)
    {
        version = default;
        if (text is null || !Valid().IsMatch(text))
            return false;
        var parts = text.Split('.');
        version = new ContractVersion(
            int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>Neben kommt nur etwas dazu, Haupt ändert oder entfernt etwas.</summary>
    public bool Supports(ContractVersion needed) => Major == needed.Major && Minor >= needed.Minor;

    public override string ToString() => $"{Major}.{Minor}";

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,3})\.(0|[1-9][0-9]{0,3})\z")]
    private static partial Regex Valid();
}
