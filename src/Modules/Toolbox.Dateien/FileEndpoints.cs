using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Toolbox.Dateien;

/// <summary>Die Routen unter /api/dateien.</summary>
internal static class FileEndpoints
{
    public static void MapFileEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/", async (CreateFile request, FileService files, CancellationToken ct) =>
        {
            var created = await files.CreateAsync(request, ct);
            return Results.Created($"/api/dateien/{created.Id}", created);
        });
        group.MapGet("/", (FileService files, CancellationToken ct) => files.ListAsync(ct));
        group.MapGet("/{id:guid}", (Guid id, FileService files, CancellationToken ct) => files.GetAsync(id, ct));
        group.MapPut("/{id:guid}/content",
                (Guid id, long offset, HttpRequest request, FileService files, CancellationToken ct)
                    => files.AppendAsync(id, offset, request.ContentLength, request.Body, ct))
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
        group.MapGet("/{id:guid}/content", async (Guid id, HttpResponse response, FileService files, CancellationToken ct) =>
        {
            var (file, content) = await files.OpenAsync(id, ct);
            // Sonst schreibt nginx die ganze Datei erst bei sich auf die Platte.
            response.Headers["X-Accel-Buffering"] = "no";
            // Mit ETag und Range setzt der Browser einen abgebrochenen Download fort.
            return Results.File(
                content, "application/octet-stream", file.Name,
                entityTag: new EntityTagHeaderValue($"\"{file.Id:n}\""), enableRangeProcessing: true);
        });
        group.MapDelete("/{id:guid}", async (Guid id, FileService files, CancellationToken ct) =>
        {
            await files.DeleteAsync(id, ct);
            return Results.NoContent();
        });
    }
}
