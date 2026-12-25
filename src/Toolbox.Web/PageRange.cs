using System.Text.RegularExpressions;

namespace Toolbox.Web;

/// <summary>Seiten eines PDFs, wie sie jemand eintippt. Eigene Datei, weil GeneratedRegex in .razor nicht geht.</summary>
internal static partial class PageRange
{
    /// <summary>Macht aus " 1 - 3 ; 7 " das, was die Toolbox versteht: "1-3,7".</summary>
    public static string Normalize(string text)
        // "1 3" meint zwei Seiten und nicht die Seite 13.
        => Spaces().Replace(NumbersApart().Replace(text.Trim().Replace(';', ',').Replace('–', '-'), ","), "");

    /// <summary>Nur die Schreibweise; wie viele Seiten es gibt, weiß erst die Toolbox.</summary>
    public static bool IsValid(string pages) => Valid().IsMatch(pages);

    [GeneratedRegex(@"^[0-9]+(-[0-9]+)?(,[0-9]+(-[0-9]+)?)*\z")]
    private static partial Regex Valid();

    [GeneratedRegex(@"(?<=[0-9])\s+(?=[0-9])")]
    private static partial Regex NumbersApart();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
