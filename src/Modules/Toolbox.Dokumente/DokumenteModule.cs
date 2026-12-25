using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Toolbox.Abstractions;

namespace Toolbox.Dokumente;

/// <summary>Ordnet PDFs und entfernt Metadaten aus PDF und DOCX. Gespeichert wird nichts; gerechnet wird in einem eigenen Prozess (<see cref="Worker"/>).</summary>
public sealed class DokumenteModule : IModule
{
    // Etwas mehr als erlaubt, damit die Ablehnung vom Modul kommt und einen verständlichen Text hat.
    private const int MaxRequestBytes = PdfLimits.MaxBytes + 1_000_000;

    public string Id => "dokumente";

    // Ohne qpdf ginge nichts. So steht der Grund auf der Webseite, statt dass jedes PDF als beschädigt gilt.
    public void ConfigureServices(IServiceCollection services, IConfiguration config) => _ = Qpdf.Program;

    public void MapEndpoints(RouteGroupBuilder group)
    {
        var files = group.MapGroup("")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            // Den Body liest der Kern selbst, deshalb steht er nur für die API-Beschreibung hier.
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, IOpenApiMediaType>
                    {
                        ["application/octet-stream"] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" },
                        },
                    },
                };
                return Task.CompletedTask;
            });
        files.MapPost("/metadata", MetadataAsync);
        files.MapPost("/metadata/remove", RemoveMetadataAsync);
        var pdf = files.MapGroup("/pdf");
        pdf.MapPost("/merge", MergeAsync);
        pdf.MapPost("/pages", PagesAsync);
        pdf.MapPost("/split", SplitAsync);
        pdf.MapPost("/rotate", RotateAsync);
        pdf.MapPost("/compress", CompressAsync);
    }

    // Nur das: Jedes Dokument ginge sonst als Text durch das Modell und zum KI-Anbieter.
    public void MapTools(ModuleTools tools)
        => tools.Read(
            "dokumente_formats",
            "Nennt die Formate und Grenzen, mit denen die Toolbox PDFs zusammenfügt, trennt, dreht und komprimiert und Metadaten "
            + "aus PDF und DOCX entfernt. Das kann der Nutzer selbst auf der Webseite der Toolbox unter „Dokumente“, ein Werkzeug dafür gibt es nicht.",
            () => new FormatInfo(["PDF"], ["PDF", "DOCX"], PdfLimits.MaxBytes, PdfLimits.MaxFiles, PdfLimits.MaxSplitPages));

    private static Task MergeAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string? sizes = null)
        => PdfLimits.ParseSizes(sizes) is null
            ? throw new RejectedException(
                $"Zum Zusammenfügen braucht es 2 bis {PdfLimits.MaxFiles} PDFs und in „sizes“ ihre Größen, etwa 180000-240000.")
            : RunAsync(http, heavy, ct, "merge", sizes!);

    private static Task PagesAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string? pages = null)
        => RunAsync(http, heavy, ct, "pages", Range(pages));

    private static Task SplitAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct)
        => RunAsync(http, heavy, ct, "split");

    private static Task RotateAsync(
        HttpContext http, IHeavyWork heavy, CancellationToken ct, string? angle = null, string? pages = null)
    {
        if (angle is not ("90" or "180" or "270"))
            throw new RejectedException("Der Winkel fehlt oder ist ungültig. Möglich sind: 90, 180, 270.");
        return pages is null
            ? RunAsync(http, heavy, ct, "rotate", angle)
            : RunAsync(http, heavy, ct, "rotate", angle, Range(pages));
    }

    private static Task CompressAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct)
        => RunAsync(http, heavy, ct, "compress");

    private static Task MetadataAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct)
        => heavy.RunAsync(http, DocumentJob("application/json", "metadata"), ct);

    private static Task RemoveMetadataAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string? type = null)
        => heavy.RunAsync(http, type switch
        {
            "pdf" => DocumentJob("application/pdf", "remove", type),
            "docx" => DocumentJob(DocxMetadata.MediaType, "remove", type),
            _ => throw new RejectedException("Der Typ fehlt oder ist ungültig. Möglich sind: pdf, docx."),
        }, ct);

    private static HeavyJob DocumentJob(string mediaType, params string[] arguments) => new()
    {
        Program = typeof(Worker),
        Arguments = arguments,
        MediaType = mediaType,
        MaxInputBytes = PdfLimits.MaxBytes,
        TooLarge = "Das Dokument ist zu groß. Erlaubt sind 30 MB.",
        TooSlow = "Das Dokument zu prüfen dauert zu lange.",
        Failed = "Das Dokument ließ sich nicht bearbeiten. Es ist beschädigt oder braucht zu viel Speicher.",
    };

    private static string Range(string? pages)
        => PageRange.Parse(pages)?.ToString()
            ?? throw new RejectedException("Der Bereich ist ungültig. Beispiel: 1-3, 7");

    private static Task RunAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, params string[] arguments)
        => heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = arguments,
                MediaType = arguments is ["split"] ? "application/zip" : "application/pdf",
                MaxInputBytes = PdfLimits.MaxBytes,
                TooLarge = "Das ist zu viel auf einmal. Erlaubt sind zusammen 30 MB.",
                TooSlow = "Das dauert zu lange. Versuch es mit weniger Seiten.",
                Failed = "Das PDF ließ sich nicht bearbeiten. Es ist beschädigt oder braucht zu viel Speicher.",
            },
            ct);

    private sealed record FormatInfo(
        IReadOnlyList<string> Input, IReadOnlyList<string> MetadataInput, int MaxBytes, int MaxFiles, int MaxSplitPages);
}
