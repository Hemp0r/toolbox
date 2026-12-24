using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Desktop.Services;

/// <summary>Macht aus einem beliebigen Text eine kurze Zeile zum Anzeigen.</summary>
public static partial class SingleLine
{
    /// <param name="maxLength">So viele sichtbare Zeichen; ein Emoji zählt als eines.</param>
    public static string Of(string text, int maxLength)
    {
        // Mehr als das braucht keine Zeile, und der Text kann 1 MiB groß sein.
        var start = text.Length > 4096 ? text[..4096] : text;
        var line = Whitespace.Replace(start, " ").Trim();
        var elements = StringInfo.ParseCombiningCharacters(line);
        return elements.Length > maxLength ? $"{line[..elements[maxLength]]}…" : line;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }
}
