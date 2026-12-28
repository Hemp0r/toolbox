using System.Globalization;
using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

/// <summary>Lässt jedes Bild von einem eigenen Prozess umwandeln, verdecken oder lesen (<see cref="Worker"/>). Gespeichert wird nichts.</summary>
internal sealed class ImageConverter(IHeavyWork heavy)
{
    public const int MaxBytes = 30_000_000;
    public const int MaxPixels = 50_000_000;

    private static string TooLarge => T($"The file is too large. The limit is 30 MB per picture.").ToString();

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
                TooSlow = T($"Converting takes too long. Try another target format.").ToString(),
                Failed = T($"The picture could not be converted. It is damaged or needs too much memory.").ToString(),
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
                T($"Unknown: mode. Possible are: {string.Join(", ", ModeNames)}."), field: "mode"),
        };
        if (string.IsNullOrEmpty(areas))
            throw new RejectedException(T($"Mark an area first."), field: "areas");
        if (areas.AsSpan().Count('_') >= RedactArea.MaxCount)
            throw new RejectedException(T($"More than {RedactArea.MaxCount} areas are not possible."), field: "areas");
        if (RedactArea.Parse(areas) is null)
            throw new RejectedException(T($"The areas are invalid."), field: "areas");
        return heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = [Worker.RedactTask, output.Name, chosen.ToString(), areas],
                MediaType = output.MediaType,
                MaxInputBytes = MaxBytes,
                TooLarge = TooLarge,
                TooSlow = T($"Hiding takes too long. Try fewer areas.").ToString(),
                Failed = T($"The areas could not be hidden. The picture is damaged or needs too much memory.").ToString(),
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
                TooSlow = T($"Reading the metadata takes too long.").ToString(),
                Failed = T($"The metadata could not be read. The picture is damaged or needs too much memory.").ToString(),
            },
            ct);

    private static OutputFormat ReadOutput(string? to)
        => ImageFormats.FindOutput(to) ?? throw new RejectedException(
            T($"The target format is missing or unknown. Possible are: {string.Join(", ", ImageFormats.OutputNames)}."),
            field: "to");

    private static ImageSize ReadSize(string? width, string? height, string? fit)
    {
        var chosen = (fit ?? "inside").ToLowerInvariant() switch
        {
            "inside" => Fit.Inside,
            "cover" => Fit.Cover,
            _ => throw new RejectedException(
                T($"Unknown: fit. Possible are: {string.Join(", ", FitNames)}."), field: "fit"),
        };
        var size = new ImageSize(ReadSide(width, "width"), ReadSide(height, "height"), chosen);
        if (size.Fit == Fit.Cover && (size.Width is null || size.Height is null))
            throw new RejectedException(T($"Cropping needs a width and a height."));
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
        throw new RejectedException(T($"Width and height must be between 1 and 50,000 pixels."), field: field);
    }

    private static string Text(int? side) => side?.ToString(CultureInfo.InvariantCulture) ?? "";
}
