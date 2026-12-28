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
/// <param name="hasQpdf">Ob es das Programm auf diesem Rechner gibt.</param>
public sealed class DokumenteModule(bool hasQpdf) : IModule
{

    // Etwas mehr als erlaubt, damit die Ablehnung vom Modul kommt und einen verständlichen Text hat.
    private const int MaxRequestBytes = PdfLimits.MaxBytes + 1_000_000;

    public DokumenteModule() : this(Qpdf.IsInstalled)
    {
    }

    public string Id => "dokumente";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
    }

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
            })
            // Ohne qpdf ginge nichts. So steht der Grund auf der Webseite, statt dass jedes PDF als beschädigt gilt.
            .AddEndpointFilter((context, next) => hasQpdf ? next(context) : throw new RejectedException(
                T($"qpdf is missing. On a Mac: brew install qpdf. On Ubuntu and Debian: apt install qpdf"),
                StatusCodes.Status503ServiceUnavailable));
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
            "Names the formats and limits Toolbox uses to merge, split, rotate and compress PDFs and to remove "
            + "metadata from PDF and DOCX. The user can do this on the Toolbox website under “Documents”; there is no "
            + "tool for it.",
            () => new FormatInfo(["PDF"], ["PDF", "DOCX"], PdfLimits.MaxBytes, PdfLimits.MaxFiles, PdfLimits.MaxSplitPages));

    private static Task MergeAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string? sizes = null)
        => PdfLimits.ParseSizes(sizes) is null
            ? throw new RejectedException(
                T($"Merging needs 2 to {PdfLimits.MaxFiles} PDFs and their sizes in “sizes”, for example 180000-240000."))
            : RunAsync(http, heavy, ct, "merge", sizes!);

    private static Task PagesAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string? pages = null)
        => RunAsync(http, heavy, ct, "pages", Range(pages));

    private static Task SplitAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct)
        => RunAsync(http, heavy, ct, "split");

    private static Task RotateAsync(
        HttpContext http, IHeavyWork heavy, CancellationToken ct, string? angle = null, string? pages = null)
    {
        if (angle is not ("90" or "180" or "270"))
            throw new RejectedException(T($"The angle is missing or invalid. Possible are: 90, 180, 270."));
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
            _ => throw new RejectedException(T($"The type is missing or invalid. Possible are: pdf, docx.")),
        }, ct);

    private static HeavyJob DocumentJob(string mediaType, params string[] arguments) => new()
    {
        Program = typeof(Worker),
        Arguments = arguments,
        MediaType = mediaType,
        MaxInputBytes = PdfLimits.MaxBytes,
        TooLarge = T($"The document is too large. The limit is 30 MB.").ToString(),
        TooSlow = T($"Checking the document takes too long.").ToString(),
        Failed = T($"The document could not be processed. It is damaged or needs too much memory.").ToString(),
    };

    private static string Range(string? pages)
        => PageRange.Parse(pages)?.ToString()
            ?? throw new RejectedException(T($"The range is invalid. Example: 1-3, 7"));

    private static Task RunAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, params string[] arguments)
        => heavy.RunAsync(
            http,
            new HeavyJob
            {
                Program = typeof(Worker),
                Arguments = arguments,
                MediaType = arguments is ["split"] ? "application/zip" : "application/pdf",
                MaxInputBytes = PdfLimits.MaxBytes,
                TooLarge = T($"This is too much at once. The limit is 30 MB in total.").ToString(),
                TooSlow = T($"This takes too long. Try fewer pages.").ToString(),
                Failed = T($"The PDF could not be processed. It is damaged or needs too much memory.").ToString(),
            },
            ct);

    private sealed record FormatInfo(
        IReadOnlyList<string> Input, IReadOnlyList<string> MetadataInput, int MaxBytes, int MaxFiles, int MaxSplitPages);
}
