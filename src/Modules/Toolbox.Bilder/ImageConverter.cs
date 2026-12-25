using System.Globalization;
using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

/// <summary>Lässt jedes Bild von einem eigenen Prozess umwandeln, verdecken oder lesen (<see cref="Worker"/>). Gespeichert wird nichts.</summary>
internal sealed class ImageConverter(IHeavyWork heavy)
{
    public const int MaxBytes = 30_000_000;
    public const int MaxPixels = 50_000_000;

    private const string TooLarge = "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.";

    public static readonly string[] FitNames = ["inside", "cover"];

    public static readonly string[] ModeNames = ["black", "pixelate"];

    public Task ConvertAsync(
        HttpContext http, string? to, bool stripMetadata, string? width, string? height, string? fit, CancellationToken ct)
    {
        var output = ReadOutput(to);
        var size = ReadSize(width, height, fit);
        return heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments =
                [
                    Worker.ConvertTask, output.Name, stripMetadata.ToString(), Text(size.Width), Text(size.Height),
                    size.Fit.ToString(),
                ],
                MediaType = output.MediaType,
                MaxInputBytes = MaxBytes,
                TooLarge = TooLarge,
                TooSlow = "Das Umwandeln dauert zu lange. Versuch es mit einem anderen Zielformat.",
                Failed = "Das Bild ließ sich nicht umwandeln. Es ist beschädigt oder braucht zu viel Speicher.",
            },
            ct);
    }

    public Task RedactAsync(HttpContext http, string? to, string? mode, string? areas, CancellationToken ct)
    {
        var output = ReadOutput(to);
        var chosen = mode?.ToLowerInvariant() switch
        {
            "black" => RedactMode.Black,
            "pixelate" => RedactMode.Pixelate,
            _ => throw new RejectedException(
                $"Unbekannt: mode. Möglich sind: {string.Join(", ", ModeNames)}.", field: "mode"),
        };
        if (string.IsNullOrEmpty(areas))
            throw new RejectedException("Markiere zuerst eine Stelle.", field: "areas");
        if (areas.AsSpan().Count('_') >= RedactArea.MaxCount)
            throw new RejectedException($"Mehr als {RedactArea.MaxCount} Stellen gehen nicht.", field: "areas");
        if (RedactArea.Parse(areas) is null)
            throw new RejectedException("Die Stellen sind ungültig.", field: "areas");
        return heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = [Worker.RedactTask, output.Name, chosen.ToString(), areas],
                MediaType = output.MediaType,
                MaxInputBytes = MaxBytes,
                TooLarge = TooLarge,
                TooSlow = "Das Verdecken dauert zu lange. Versuch es mit weniger Stellen.",
                Failed = "Die Stellen ließen sich nicht verdecken. Das Bild ist beschädigt oder braucht zu viel Speicher.",
            },
            ct);
    }

    public Task ReadMetadataAsync(HttpContext http, CancellationToken ct)
        => heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = [Worker.MetadataTask],
                MediaType = "application/json",
                MaxInputBytes = MaxBytes,
                TooLarge = TooLarge,
                TooSlow = "Das Lesen der Metadaten dauert zu lange.",
                Failed = "Die Metadaten ließen sich nicht lesen. Das Bild ist beschädigt oder braucht zu viel Speicher.",
            },
            ct);

    private static OutputFormat ReadOutput(string? to)
        => ImageFormats.FindOutput(to) ?? throw new RejectedException(
            $"Das Zielformat fehlt oder ist unbekannt. Möglich sind: {string.Join(", ", ImageFormats.OutputNames)}.",
            field: "to");

    private static ImageSize ReadSize(string? width, string? height, string? fit)
    {
        var chosen = (fit ?? "inside").ToLowerInvariant() switch
        {
            "inside" => Fit.Inside,
            "cover" => Fit.Cover,
            _ => throw new RejectedException(
                $"Unbekannt: fit. Möglich sind: {string.Join(", ", FitNames)}.", field: "fit"),
        };
        var size = new ImageSize(ReadSide(width, "width"), ReadSide(height, "height"), chosen);
        if (size.Fit == Fit.Cover && (size.Width is null || size.Height is null))
            throw new RejectedException("Zum Zuschneiden braucht es Breite und Höhe.");
        return size;
    }

    // Als Text, damit auch "abc" eine verständliche Meldung bekommt.
    private static int? ReadSide(string? text, string field)
    {
        if (text is null)
            return null;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var side)
            && side is >= 1 and <= ImageSize.MaxSide)
            return side;
        throw new RejectedException("Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.", field: field);
    }

    private static string Text(int? side) => side?.ToString(CultureInfo.InvariantCulture) ?? "";
}
