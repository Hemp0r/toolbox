using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Web;

/// <summary>Zeiten aus Dokumenten: "D:20250102030405+01'00'" im PDF, "2025-01-02T03:04:05Z" in XMP und DOCX.</summary>
public static partial class DocumentDate
{
    /// <returns>Lesbar und so, wie sie im Dokument steht, nicht umgerechnet. Unverständliches bleibt, wie es ist.</returns>
    public static string Text(string value)
    {
        var match = Known().Match(value);
        if (!match.Success || !DateTime.TryParseExact(
                $"{match.Groups[1].Value}{match.Groups[2].Value}{match.Groups[3].Value}", "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return value;
        var text = day.ToString("d", CultureInfo.CurrentCulture);
        if (!match.Groups[4].Success)
            return text;
        var minutes = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture);
        text += $", {day.AddMinutes(minutes).ToString("t", CultureInfo.CurrentCulture)}";
        return match.Groups[7].Success ? $"{text} (UTC{match.Groups[7].Value}:{match.Groups[8].Value})"
            : match.Groups[6].Success ? $"{text} (UTC)"
            : text;
    }

    [GeneratedRegex(@"^(?:D:)?([0-9]{4})-?([0-9]{2})-?([0-9]{2})(?:T?([01][0-9]|2[0-3]):?([0-5][0-9])(?::?[0-9]{2}(?:\.[0-9]+)?)?(?:(Z)(?:00'?00)?'?|([+-][0-9]{2})[:']?([0-9]{2})'?)?)?$")]
    private static partial Regex Known();
}
