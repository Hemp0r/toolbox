using System.Globalization;

namespace Toolbox.Web;

/// <summary>Größen wie in Finder und Explorer mit Komma, unabhängig von der Sprache des Browsers.</summary>
public static class FileSize
{
    public static string Text(long bytes) => bytes switch
    {
        < 1000 => $"{bytes} Byte",
        < 999_950 => Number(bytes / 1000d, "KB"),
        < 999_950_000 => Number(bytes / 1_000_000d, "MB"),
        _ => Number(bytes / 1_000_000_000d, "GB"),
    };

    private static string Number(double value, string unit)
        => $"{value.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',')} {unit}";
}
