using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

/// <summary>Lässt jedes Bild von einem eigenen Prozess umwandeln (<see cref="Worker"/>). Gespeichert wird nichts.</summary>
internal sealed class ImageConverter(IHeavyWork heavy)
{
    public const int MaxBytes = 30_000_000;
    public const int MaxPixels = 50_000_000;

    public Task ConvertAsync(HttpContext http, string? to, bool stripMetadata, CancellationToken ct)
    {
        var output = ImageFormats.FindOutput(to) ?? throw new RejectedException(
            $"Das Zielformat fehlt oder ist unbekannt. Möglich sind: {string.Join(", ", ImageFormats.OutputNames)}.",
            field: "to");
        return heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = [output.Name, stripMetadata.ToString()],
                MediaType = output.MediaType,
                MaxInputBytes = MaxBytes,
                TooLarge = "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.",
                TooSlow = "Das Umwandeln dauert zu lange. Versuch es mit einem anderen Zielformat.",
                Failed = "Das Bild ließ sich nicht umwandeln. Es ist beschädigt oder braucht zu viel Speicher.",
            },
            ct);
    }
}
