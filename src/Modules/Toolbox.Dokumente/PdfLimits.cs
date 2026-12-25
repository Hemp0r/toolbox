using System.Globalization;

namespace Toolbox.Dokumente;

/// <summary>Was für PDFs gilt, im Modul und in seinem Programm gleich.</summary>
internal static class PdfLimits
{
    public const int MaxBytes = 30_000_000;
    public const int MaxFiles = 50;
    public const int MaxSplitPages = 500;

    /// <returns>Die Größen aus einem Text wie "180000-240000"; null, wenn er ungültig ist.</returns>
    public static int[]? ParseSizes(string? text)
    {
        var parts = (text ?? "").Split('-');
        if (parts.Length is < 2 or > MaxFiles)
            return null;
        var sizes = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out sizes[i]))
                return null;
        return sizes;
    }
}
