using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Microsoft.Net.Http.Headers;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>Die Routen unter /api/snippets.</summary>
internal static class SnippetEndpoints
{
    // Escapes vergrößern den Text im JSON, entscheidend ist die Größe des Inhalts.
    private const int MaxJsonBytes = 8 * SnippetService.MaxContentBytes;
    private const string PlainText = "text/plain";
    private const string Json = "application/json";

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static void MapSnippetEndpoints(this RouteGroupBuilder group)
    {
        // Die Handler lesen den Body selbst, deshalb steht er nur für die API-Beschreibung hier.
        // "Accepts" ginge nicht: das weist andere Typen schon vor der Anmeldeprüfung und ohne Erklärung ab.
        group.MapPost("/", CreateAsync).AddOpenApiOperationTransformer(async (operation, context, ct) =>
            operation.RequestBody = RequestBody(
                (Json, await JsonSchemaAsync<CreateSnippet>(context, ct, required: "content"),
                    new JsonObject { ["content"] = "Hello Toolbox" }),
                (PlainText, new OpenApiSchema { Type = JsonSchemaType.String }, null)));
        group.MapGet("/", ListAsync);
        group.MapGet("/latest/raw", LatestRawAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapGet("/{id:guid}/raw", RawAsync);
        group.MapPatch("/{id:guid}", UpdateAsync).AddOpenApiOperationTransformer(async (operation, context, ct) =>
            operation.RequestBody = RequestBody((Json, await JsonSchemaAsync<UpdateSnippet>(context, ct),
                new JsonObject { ["title"] = "New title" })));
        group.MapDelete("/{id:guid}", DeleteAsync);
    }

    // Ohne Beispiel füllt die Testseite jedes Feld vor, auch "pinned": true.
    private static OpenApiRequestBody RequestBody(
        params (string Type, OpenApiSchema Schema, JsonNode? Example)[] content) => new()
    {
        Required = true,
        Content = content.ToDictionary(
            c => c.Type,
            c => (IOpenApiMediaType)new OpenApiMediaType { Schema = c.Schema, Example = c.Example }),
    };

    /// <param name="required">Die Felder, ohne die der Server ablehnt; alle anderen dürfen fehlen.</param>
    private static async Task<OpenApiSchema> JsonSchemaAsync<T>(
        OpenApiOperationTransformerContext context, CancellationToken ct, params string[] required)
    {
        var schema = await context.GetOrCreateSchemaAsync(typeof(T), cancellationToken: ct);
        // Aus dem Record abgeleitet wäre jedes Feld Pflicht.
        schema.Required = required.ToHashSet();
        return schema;
    }

    private static async Task<IResult> CreateAsync(
        HttpRequest http, SnippetService snippets, IOptions<JsonOptions> json, CancellationToken ct)
    {
        var request = MediaType(http) switch
        {
            PlainText => new CreateSnippet(await ReadTextAsync(http.Body, ct), null, false, null),
            Json => await ReadJsonAsync<CreateSnippet>(http.Body, json.Value, ct),
            _ => throw UnsupportedMediaType(),
        };
        var created = await snippets.CreateAsync(request, ct);
        return Results.Created($"/api/snippets/{created.Id}", created);
    }

    private static async Task<IResult> ListAsync(
        SnippetService snippets, CancellationToken ct, int page = 1, int pageSize = SnippetService.DefaultPageSize)
        => Results.Ok(await snippets.ListAsync(page, pageSize, ct));

    private static async Task<IResult> LatestRawAsync(SnippetService snippets, CancellationToken ct)
        => Raw(await snippets.LatestContentAsync(ct));

    private static async Task<IResult> RawAsync(Guid id, SnippetService snippets, CancellationToken ct)
        => Raw(await snippets.ContentAsync(id, ct));

    private static async Task<IResult> GetAsync(Guid id, SnippetService snippets, CancellationToken ct)
        => Results.Ok(await snippets.GetAsync(id, ct));

    private static async Task<IResult> UpdateAsync(
        Guid id, HttpRequest http, SnippetService snippets, IOptions<JsonOptions> json, CancellationToken ct)
    {
        if (MediaType(http) != Json)
            throw UnsupportedMediaType();
        return Results.Ok(await snippets.UpdateAsync(
            id, await ReadJsonAsync<UpdateSnippet>(http.Body, json.Value, ct), ct));
    }

    private static async Task<IResult> DeleteAsync(Guid id, SnippetService snippets, CancellationToken ct)
    {
        await snippets.DeleteAsync(id, ct);
        return Results.NoContent();
    }

    // Als Bytes und immer text/plain; nosniff setzt der Kern für alles unter /api.
    private static IResult Raw(string content)
        => Results.Bytes(Encoding.UTF8.GetBytes(content), "text/plain; charset=utf-8");

    /// <returns>Der Medientyp; null, wenn er fehlt oder einen anderen Zeichensatz als UTF-8 nennt.</returns>
    private static string? MediaType(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type))
            return null;
        var charset = HeaderUtilities.RemoveQuotes(type.Charset);
        return charset.HasValue && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
            ? null
            : type.MediaType.Value?.ToLowerInvariant();
    }

    private static async Task<string> ReadTextAsync(Stream body, CancellationToken ct)
    {
        // Selbst dekodieren: ein StreamReader würde das BOM entfernen.
        var bytes = await ReadAsync(body, SnippetService.MaxContentBytes, ct);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new RejectedException(T($"The text is not valid UTF-8."), field: "content");
        }
    }

    private static async Task<TBody> ReadJsonAsync<TBody>(Stream body, JsonOptions options, CancellationToken ct)
        where TBody : class
    {
        var bytes = await ReadAsync(body, MaxJsonBytes, ct);
        try
        {
            if (await JsonSerializer.DeserializeAsync<TBody>(
                new MemoryStream(bytes), options.SerializerOptions, ct) is { } value)
                return value;
        }
        // Die Meldung des Parsers bleibt draußen, sie kann Teile des Inhalts nennen.
        catch (JsonException)
        {
        }

        throw new RejectedException(T($"This is not valid JSON with valid Unicode."), field: "body");
    }

    /// <summary>Lehnt ab, wenn der Body größer als <paramref name="limit"/> ist.</summary>
    private static async Task<byte[]> ReadAsync(Stream body, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
                throw SnippetService.TooLarge();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static RejectedException UnsupportedMediaType() => new(
        T($"Allowed are {PlainText} and {Json}, both in UTF-8. Changes only accept {Json}."),
        StatusCodes.Status415UnsupportedMediaType);
}
