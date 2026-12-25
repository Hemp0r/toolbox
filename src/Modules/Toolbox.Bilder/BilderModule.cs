using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

/// <summary>Wandelt Bilder in andere Formate um und verkleinert sie. Gespeichert wird nichts.</summary>
public sealed class BilderModule : IModule
{
    // Etwas mehr als erlaubt, damit die Ablehnung vom Modul kommt und einen verständlichen Text hat.
    private const int MaxRequestBytes = ImageConverter.MaxBytes + 1_000_000;

    public string Id => "bilder";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
        => services.AddSingleton<ImageConverter>();

    public void MapEndpoints(RouteGroupBuilder group)
        => group.MapPost("/convert", ConvertAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            // Der Handler liest den Body selbst, deshalb steht er nur für die API-Beschreibung hier.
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

    // Umwandeln bekommt kein Werkzeug: jedes Foto ginge als Text durch das Modell und zum KI-Anbieter.
    public void MapTools(ModuleTools tools)
        => tools.Read(
            "bilder_formats",
            "Nennt die Formate und Grenzen, mit denen die Toolbox Bilder umwandelt und verkleinert: auf Breite und Höhe in "
            + "Pixel, eingepasst (inside) oder aus der Mitte zugeschnitten (cover), nie vergrößert. Das kann der Nutzer "
            + "selbst auf der Webseite der Toolbox unter „Bilder“, ein Werkzeug dafür gibt es nicht.",
            () => new FormatInfo(
                ImageFormats.InputNames, ImageFormats.OutputNames, ImageConverter.MaxBytes, ImageConverter.MaxPixels,
                ImageConverter.FitNames, ImageSize.MaxSide));

    private static Task ConvertAsync(
        HttpContext http, ImageConverter converter, CancellationToken ct, string? to = null, bool stripMetadata = false,
        string? width = null, string? height = null, string? fit = null)
        => converter.ConvertAsync(http, to, stripMetadata, width, height, fit, ct);

    private sealed record FormatInfo(
        IReadOnlyList<string> Input, IReadOnlyList<string> Output, int MaxBytes, int MaxPixels,
        IReadOnlyList<string> Fit, int MaxSide);
}
