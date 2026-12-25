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
        foreach (var area in areas)
        {
            var (left, top, right, bottom) = area.In((int)image.Width, (int)image.Height);
            // Kleine Stellen bekommen weniger Blöcke, sonst bliebe Text lesbar.
            var edge = mode == RedactMode.Black
                ? int.MaxValue
                : Math.Max(MinBlock, (Math.Min(right - left, bottom - top) + MaxBlocks - 1) / MaxBlocks);
            for (var y = top; y < bottom;)
            {
                // Der Rest gehört zum letzten Block, ein schmaler eigener verriete mehr.
                var end = bottom - y < 2L * edge ? bottom : y + edge;
                Cover(pixels, alpha, mode, left, y, right, end, edge);
                y = end;
            }
        }
    }

    /// <summary>Verdeckt eine Reihe von Blöcken.</summary>
    private static void Cover(
        IPixelCollection<byte> pixels, int? alpha, RedactMode mode, int left, int top, int right, int bottom, int edge)
    {
        var channels = (int)pixels.Channels;
        var width = right - left;
        var blocks = Math.Max(1, width / edge);
        var row = new byte[width * channels];
        if (mode == RedactMode.Pixelate)
        {
            var sums = new long[blocks * channels];
            for (var y = top; y < bottom; y++)
            {
                var before = pixels.GetArea(left, y, (uint)width, 1)!;
                for (var x = 0; x < width; x++)
                {
                    var block = Math.Min(x / edge, blocks - 1) * channels;
                    // Durchsichtiges zählt so, wie man es sieht: auf Weiß.
                    var visible = alpha is null ? 255 : before[x * channels + alpha.Value];
                    for (var channel = 0; channel < channels; channel++)
                        sums[block + channel] += before[x * channels + channel] * visible + 255 * (255 - visible);
                }
            }
            for (var x = 0; x < width; x++)
            {
                var block = Math.Min(x / edge, blocks - 1);
                var count = 255L * (bottom - top) * ((block == blocks - 1 ? width : (block + 1) * edge) - block * edge);
                for (var channel = 0; channel < channels; channel++)
                    row[x * channels + channel] = (byte)((sums[block * channels + channel] + count / 2) / count);
            }
        }
        if (alpha is not null)
            for (var at = alpha.Value; at < row.Length; at += channels)
                row[at] = 255;
        for (var y = top; y < bottom; y++)
            pixels.SetArea(left, y, (uint)width, 1, row);
    }
}
