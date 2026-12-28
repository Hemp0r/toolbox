using System.Globalization;
using ImageMagick;

namespace Toolbox.Bilder;

internal enum RedactMode
{
    /// <summary>Deckend schwarz.</summary>
    Black,

    /// <summary>Grobe Blöcke, jeder in seiner Durchschnittsfarbe.</summary>
    Pixelate,
}

/// <summary>Eine Stelle in Hunderttausendsteln von Breite und Höhe des aufrechten Bildes.</summary>
internal readonly record struct RedactArea(int X, int Y, int Width, int Height)
{
    public const int Whole = 100_000;
    public const int MaxCount = 100;

    /// <summary>Liest "x-y-w-h_x-y-w-h".</summary>
    /// <returns>null, wenn etwas davon ungültig ist.</returns>
    public static RedactArea[]? Parse(string text)
    {
        var parts = text.Split('_');
        var areas = new RedactArea[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Split('-') is not [var x, var y, var width, var height]
                || Read(x) is not { } left || Read(y) is not { } top
                || Read(width) is not (> 0 and var across) || Read(height) is not (> 0 and var down)
                || left + across > Whole || top + down > Whole)
                return null;
            areas[i] = new RedactArea(left, top, across, down);
        }
        return areas;
    }

    /// <summary>Die Pixel der Stelle, nach außen gerundet: Ein angeschnittenes Pixel ist ganz verdeckt.</summary>
    public (int Left, int Top, int Right, int Bottom) In(int width, int height)
        => (Down(X, width), Down(Y, height), Up(X + Width, width), Up(Y + Height, height));

    private static int Down(int part, int side) => (int)((long)part * side / Whole);

    private static int Up(int part, int side) => (int)(((long)part * side + Whole - 1) / Whole);

    private static int? Read(string text)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value <= Whole ? value : null;
}

/// <summary>
/// Überschreibt Stellen in den Pixeln selbst. Danach ist jedes Pixel darin deckend, auch wo das Original durchsichtig war:
/// Unter der Durchsichtigkeit stünde sonst noch die alte Farbe.
/// </summary>
internal static class Redaction
{
    private const int MinBlock = 16;
    // Mit acht Reihen ließ sich ein Kennzeichen noch lesen, mit vier nicht mehr.
    private const int MaxBlocks = 4;

    /// <param name="image">Schon aufrecht gedreht.</param>
    public static void Apply(MagickImage image, RedactMode mode, IReadOnlyList<RedactArea> areas)
    {
        // Null ist nur hier Schwarz, in Lab zum Beispiel nicht.
        if (image.ColorSpace is not (ColorSpace.sRGB or ColorSpace.Gray))
            image.ColorSpace = ColorSpace.sRGB;
        // Ohne Farbtabelle: Sie kennt den Durchschnitt nicht und nennte weiter Farben, die verdeckt sind.
        image.ClassType = ClassType.Direct;

        using var pixels = image.GetPixels();
        var alpha = (int?)pixels.GetChannelIndex(PixelChannel.Alpha);
        var boxes = areas.Select(area =>
        {
            var (left, top, right, bottom) = area.In((int)image.Width, (int)image.Height);
            return new Box(left, top, right, bottom);
        }).ToList();
        if (mode == RedactMode.Black)
            foreach (var box in boxes)
                Blacken(pixels, alpha, box);
        else
            foreach (var group in Group(boxes))
                Pixelate(pixels, alpha, group);
    }

    private static void Blacken(IPixelCollection<byte> pixels, int? alpha, Box box)
    {
        var row = new byte[(box.Right - box.Left) * (int)pixels.Channels];
        MakeOpaque(row, alpha, (int)pixels.Channels);
        for (var y = box.Top; y < box.Bottom; y++)
            pixels.SetArea(box.Left, y, (uint)(box.Right - box.Left), 1, row);
    }

    /// <summary>
    /// Stellen, die sich berühren oder fast berühren, gehören zusammen: Aus lauter schmalen Streifen mit je eigenen,
    /// feinen Blöcken ließe sich Text darunter wieder lesen.
    /// </summary>
    private static List<List<Box>> Group(List<Box> boxes)
    {
        var groups = new List<List<Box>>();
        foreach (var box in boxes)
        {
            var near = groups.Where(group => group.Any(box.IsNear)).ToList();
            groups.RemoveAll(near.Contains);
            groups.Add([box, .. near.SelectMany(group => group)]);
        }
        return groups;
    }

    /// <summary>Legt ein Raster über alle Stellen zusammen. Verdeckt wird davon nur, was in einer Stelle liegt.</summary>
    private static void Pixelate(IPixelCollection<byte> pixels, int? alpha, List<Box> group)
    {
        var all = new Box(group.Min(b => b.Left), group.Min(b => b.Top), group.Max(b => b.Right), group.Max(b => b.Bottom));
        var edge = all.Edge;
        var channels = (int)pixels.Channels;
        // Der Rest gehört zum letzten Block, ein schmaler eigener verriete mehr.
        var columns = Math.Max(1, (all.Right - all.Left) / edge);
        int Column(int x) => Math.Min((x - all.Left) / edge, columns - 1);

        for (var top = all.Top; top < all.Bottom;)
        {
            var bottom = all.Bottom - top < 2L * edge ? all.Bottom : top + edge;
            var sums = new long[columns * channels];
            var counts = new long[columns];
            for (var y = top; y < bottom; y++)
                foreach (var (left, right) in Spans(group, y))
                {
                    var before = pixels.GetArea(left, y, (uint)(right - left), 1)!;
                    for (var x = left; x < right; x++)
                    {
                        var at = (x - left) * channels;
                        var column = Column(x);
                        // Durchsichtiges zählt so, wie man es sieht: auf Weiß.
                        var visible = alpha is null ? 255 : before[at + alpha.Value];
                        for (var channel = 0; channel < channels; channel++)
                            sums[column * channels + channel] += before[at + channel] * visible + 255 * (255 - visible);
                        counts[column] += 255;
                    }
                }

            var colors = new byte[sums.Length];
            for (var i = 0; i < colors.Length; i++)
                if (counts[i / channels] is > 0 and var count)
                    colors[i] = (byte)((sums[i] + count / 2) / count);
            MakeOpaque(colors, alpha, channels);

            for (var y = top; y < bottom; y++)
                foreach (var (left, right) in Spans(group, y))
                {
                    var row = new byte[(right - left) * channels];
                    for (var x = left; x < right; x++)
                        colors.AsSpan(Column(x) * channels, channels).CopyTo(row.AsSpan((x - left) * channels));
                    pixels.SetArea(left, y, (uint)(right - left), 1, row);
                }
            top = bottom;
        }
    }

    /// <summary>Was in dieser Zeile in einer Stelle liegt, jedes Pixel nur einmal.</summary>
    private static List<(int Left, int Right)> Spans(List<Box> group, int y)
    {
        var spans = new List<(int Left, int Right)>();
        foreach (var box in group.Where(box => box.Top <= y && y < box.Bottom).OrderBy(box => box.Left))
            if (spans.Count > 0 && box.Left <= spans[^1].Right)
                spans[^1] = (spans[^1].Left, Math.Max(spans[^1].Right, box.Right));
            else
                spans.Add((box.Left, box.Right));
        return spans;
    }

    private static void MakeOpaque(byte[] row, int? alpha, int channels)
    {
        if (alpha is not null)
            for (var at = alpha.Value; at < row.Length; at += channels)
                row[at] = 255;
    }

    /// <summary>Eine Stelle in Pixeln, rechts und unten nicht mehr dabei.</summary>
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        /// <summary>Kante eines Blocks. Kleine Stellen bekommen weniger Blöcke, sonst bliebe Text lesbar.</summary>
        public int Edge => Math.Max(MinBlock, (Math.Min(Right - Left, Bottom - Top) + MaxBlocks - 1) / MaxBlocks);

        public bool IsNear(Box other)
            => Math.Max(
                Math.Max(Left - other.Right, other.Left - Right), Math.Max(Top - other.Bottom, other.Top - Bottom))
                <= Math.Min(Edge, other.Edge);
    }
}
