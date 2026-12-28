using System.Globalization;

namespace Toolbox.Dokumente;

/// <summary>
/// Seiten wie "1-3, 7". Nur Zahlen kommen hier heraus: Die Schreibweise von qpdf kennt mehr, und nichts davon soll ein
/// Nutzer erreichen.
/// </summary>
internal sealed class PageRange
{
    private readonly List<(int From, int To)> _parts;

    private PageRange(List<(int From, int To)> parts) => _parts = parts;

    /// <summary>Die höchste genannte Seite.</summary>
    public int Last => _parts.Max(p => p.To);

    public bool Contains(int page) => _parts.Exists(p => p.From <= page && page <= p.To);

    /// <returns>null, wenn es kein gültiger Bereich ist.</returns>
    public static PageRange? Parse(string? text)
    {
        var parts = new List<(int From, int To)>();
        foreach (var part in (text ?? "").Split(','))
        {
            var ends = part.Split('-');
            if (ends.Length > 2 || Number(ends[0]) is not { } from || Number(ends[^1]) is not { } to || from > to)
                return null;
            parts.Add((from, to));
        }
        return new PageRange(parts);
    }

    /// <summary>Jede Seite nur einmal: "1, 1-2" drehte qpdf die erste sonst zweimal.</summary>
    public PageRange Distinct()
    {
        var parts = new List<(int From, int To)>();
        foreach (var (from, to) in _parts.Order())
        {
            if (parts is [.., var last] && from <= last.To)
                parts[^1] = (last.From, Math.Max(last.To, to));
            else
                parts.Add((from, to));
        }
        return new PageRange(parts);
    }

    /// <summary>So versteht es auch qpdf.</summary>
    public override string ToString()
        => string.Join(',', _parts.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.From}-{p.To}")));

    private static int? Number(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || !text.All(char.IsAsciiDigit))
            return null;
        // Was nicht mehr passt, ist auf jeden Fall mehr, als ein PDF Seiten hat.
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return int.MaxValue;
        return number == 0 ? null : number;
    }
}
