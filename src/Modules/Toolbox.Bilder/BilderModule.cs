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

/// <summary>Wandelt Bilder in andere Formate um. Gespeichert wird nichts.</summary>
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
            "Nennt die Formate und Grenzen, mit denen die Toolbox Bilder umwandelt. Umwandeln kann der Nutzer selbst auf "
            + "der Webseite der Toolbox unter „Bilder“, ein Werkzeug dafür gibt es nicht.",
            () => new FormatInfo(
                ImageFormats.InputNames, ImageFormats.OutputNames, ImageConverter.MaxBytes, ImageConverter.MaxPixels));

    private static async Task ConvertAsync(
        HttpContext http, ImageConverter converter, CancellationToken ct, string? to = null, bool stripMetadata = false)
    {
        using var turn = await converter.EnterAsync(ct);
        using var image = await converter.ConvertAsync(
            http.Request.Body, http.Request.ContentLength, to, stripMetadata, ct);
        http.Response.ContentType = image.MediaType;
        http.Response.ContentLength = image.Content.Length;
        await image.Content.CopyToAsync(http.Response.Body, ct);
    }

    private sealed record FormatInfo(
        IReadOnlyList<string> Input, IReadOnlyList<string> Output, int MaxBytes, int MaxPixels);
}
