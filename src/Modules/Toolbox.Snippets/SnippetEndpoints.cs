using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Microsoft.Net.Http.Headers;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>Die Routen unter /api/snippets.</summary>
internal static class SnippetEndpoints
{
    private const int MaxContentBytes = 1024 * 1024;
    // Escapes vergrößern den Text im JSON, entscheidend ist die Größe des Inhalts.
    private const int MaxJsonBytes = 8 * MaxContentBytes;
    private const int MaxTitleLength = 200;
    private const int MaxPerUser = 1000;
    private const long MaxBytesPerUser = 100 * MaxContentBytes;
    private const int PreviewLength = 200;
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const string PlainText = "text/plain";
    private const string Json = "application/json";

    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static void MapSnippetEndpoints(this RouteGroupBuilder group)
    {
        // Die Handler lesen den Body selbst, deshalb steht er nur für die API-Beschreibung hier.
        // "Accepts" ginge nicht: das weist andere Typen schon vor der Anmeldeprüfung und ohne Erklärung ab.
        group.MapPost("/", CreateAsync).AddOpenApiOperationTransformer(async (operation, context, ct) =>
            operation.RequestBody = RequestBody(
                (Json, await JsonSchemaAsync<CreateSnippet>(context, ct, required: "content"),
                    new JsonObject { ["content"] = "Hallo Toolbox" }),
                (PlainText, new OpenApiSchema { Type = JsonSchemaType.String }, null)));
        group.MapGet("/", ListAsync);
        group.MapGet("/latest/raw", LatestRawAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapGet("/{id:guid}/raw", RawAsync);
        group.MapPatch("/{id:guid}", UpdateAsync).AddOpenApiOperationTransformer(async (operation, context, ct) =>
            operation.RequestBody = RequestBody((Json, await JsonSchemaAsync<UpdateSnippet>(context, ct),
                new JsonObject { ["title"] = "Neuer Titel" })));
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
        HttpRequest http, SnippetsDbContext db, ICurrentUser user, TimeProvider time,
        IOptions<JsonOptions> json, CancellationToken ct)
    {
        CreateSnippet request;
        switch (MediaType(http))
        {
            case PlainText:
                // Selbst dekodieren: ein StreamReader würde das BOM entfernen.
                if (await ReadAsync(http.Body, MaxContentBytes, ct) is not { } bytes)
                    return TooLarge();
                try
                {
                    request = new CreateSnippet(StrictUtf8.GetString(bytes), null, false, null);
                }
                catch (DecoderFallbackException)
                {
                    return Invalid("content", "Der Text ist kein gültiges UTF-8.");
                }
                break;

            case Json:
                var (body, problem) = await ReadJsonAsync<CreateSnippet>(http.Body, json.Value, ct);
                if (body is null)
                    return problem!;
                request = body;
                break;

            default:
                return UnsupportedMediaType();
        }

        var now = time.GetUtcNow().UtcDateTime;
        var expiresAt = ToUtc(request.ExpiresAt);
        // Aus JSON kann trotz des Typs auch null ankommen.
        if (string.IsNullOrEmpty(request.Content))
            return Invalid("content", "Der Inhalt darf nicht leer sein.");
        var size = Encoding.UTF8.GetByteCount(request.Content);
        if (size > MaxContentBytes)
            return TooLarge();
        if (request.Title?.Length > MaxTitleLength)
            return TitleTooLong();
        if (request.Pinned && expiresAt is not null)
            return Invalid("expiresAt", "Angepinnte Snippets laufen nicht ab.");
        if (expiresAt <= now)
            return Invalid("expiresAt", "Der Ablauf muss in der Zukunft liegen.");

        var snippet = new Snippet
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            Content = request.Content,
            Size = size,
            Title = NullIfEmpty(request.Title),
            CreatedAt = now,
            ExpiresAt = request.Pinned ? null : expiresAt ?? now + Lifetime,
        };
        if (!await TrySaveAsync(db, snippet, now, ct))
            return StorageFull();
        return Results.Created($"/api/snippets/{snippet.Id}", ToDto(snippet));
    }

    /// <returns>false, wenn der Nutzer damit über seiner Obergrenze läge.</returns>
    private static async Task<bool> TrySaveAsync(
        SnippetsDbContext db, Snippet snippet, DateTime now, CancellationToken ct)
    {
        // Sperrt SQLite von Anfang an zum Schreiben: gleichzeitige Anfragen prüfen nacheinander.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var fits = await FitsAsync();
        if (!fits)
        {
            await db.Snippets.Where(s => s.UserId == snippet.UserId && s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
            fits = await FitsAsync();
        }

        if (fits)
        {
            db.Snippets.Add(snippet);
            await db.SaveChangesAsync(ct);
        }
        // Auch ohne Platz: das Abgelaufene bleibt gelöscht.
        await transaction.CommitAsync(ct);
        return fits;

        async Task<bool> FitsAsync()
        {
            var (count, bytes) = await db.UsageAsync(snippet.UserId, ct);
            return count < MaxPerUser && bytes + snippet.Size <= MaxBytesPerUser;
        }
    }

    private static async Task<IResult> ListAsync(
        SnippetsDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct,
        int page = 1, int pageSize = DefaultPageSize)
    {
        if (page < 1)
            return Invalid("page", "Die erste Seite ist 1.");
        if (pageSize is < 1 or > MaxPageSize)
            return Invalid("pageSize", $"Erlaubt sind 1 bis {MaxPageSize}.");

        var visible = db.VisibleTo(user.Id, time.GetUtcNow().UtcDateTime);
        var total = await visible.CountAsync(ct);
        var rows = await Newest(visible)
            .Skip((int)Math.Min((page - 1L) * pageSize, int.MaxValue))
            .Take(pageSize)
            // Nur den Anfang laden. SQLite zählt Codepunkte, das sind nie weniger als die Zeichen der Vorschau.
            .Select(s => new
            {
                s.Id, s.Title, Start = s.Content.Substring(0, PreviewLength + 1), s.CreatedAt, s.ExpiresAt,
            })
            .ToListAsync(ct);

        var items = rows.Select(s => new SnippetListItem(
            s.Id, s.Title, Preview(s.Start), s.CreatedAt, s.ExpiresAt, s.ExpiresAt is null));
        return Results.Ok(new SnippetPage([.. items], page, pageSize, total));
    }

    private static async Task<IResult> LatestRawAsync(
        SnippetsDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct)
        => Raw(await Newest(db.VisibleTo(user.Id, time.GetUtcNow().UtcDateTime))
            .Select(s => s.Content)
            .FirstOrDefaultAsync(ct));

    private static async Task<IResult> RawAsync(
        Guid id, SnippetsDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct)
        => Raw(await db.VisibleTo(user.Id, time.GetUtcNow().UtcDateTime)
            .Where(s => s.Id == id)
            .Select(s => s.Content)
            .FirstOrDefaultAsync(ct));

    private static async Task<IResult> GetAsync(
        Guid id, SnippetsDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct)
        => await db.VisibleTo(user.Id, time.GetUtcNow().UtcDateTime).SingleOrDefaultAsync(s => s.Id == id, ct)
            is { } snippet ? Results.Ok(ToDto(snippet)) : Results.NotFound();

    private static async Task<IResult> UpdateAsync(
        Guid id, HttpRequest http, SnippetsDbContext db, ICurrentUser user, TimeProvider time,
        IOptions<JsonOptions> json, CancellationToken ct)
    {
        if (MediaType(http) != Json)
            return UnsupportedMediaType();
        var (request, problem) = await ReadJsonAsync<UpdateSnippet>(http.Body, json.Value, ct);
        if (request is null)
            return problem!;

        if (request.Title?.Length > MaxTitleLength)
            return TitleTooLong();

        var now = time.GetUtcNow().UtcDateTime;
        var snippet = await db.VisibleTo(user.Id, now).SingleOrDefaultAsync(s => s.Id == id, ct);
        if (snippet is null)
            return Results.NotFound();

        var pinned = snippet.ExpiresAt is null;
        var expiresAt = ToUtc(request.ExpiresAt);
        if (expiresAt is not null && (request.Pinned ?? pinned))
            return Invalid("expiresAt", "Angepinnte Snippets laufen nicht ab. Zum Befristen pinned=false mitschicken.");
        if (expiresAt <= now)
            return Invalid("expiresAt", "Der Ablauf muss in der Zukunft liegen.");

        if (request.Title is not null)
            snippet.Title = NullIfEmpty(request.Title);
        if (request.Pinned == true)
            snippet.ExpiresAt = null;
        else if (expiresAt is not null)
            snippet.ExpiresAt = expiresAt;
        else if (request.Pinned == false && pinned)
            snippet.ExpiresAt = now + Lifetime;

        await db.SaveChangesAsync(ct);
        return Results.Ok(ToDto(snippet));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, SnippetsDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct)
        => await db.VisibleTo(user.Id, time.GetUtcNow().UtcDateTime).Where(s => s.Id == id).ExecuteDeleteAsync(ct) > 0
            ? Results.NoContent()
            : Results.NotFound();

    private static IOrderedQueryable<Snippet> Newest(IQueryable<Snippet> snippets)
        => snippets.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id);

    private static SnippetDto ToDto(Snippet s)
        => new(s.Id, s.Title, s.Content, s.CreatedAt, s.ExpiresAt, s.ExpiresAt is null);

    // Als Bytes und immer text/plain; nosniff setzt der Kern für alles unter /api.
    private static IResult Raw(string? content)
        => content is null
            ? Results.NotFound()
            : Results.Bytes(Encoding.UTF8.GetBytes(content), "text/plain; charset=utf-8");

    /// <returns>Höchstens <see cref="PreviewLength"/> Zeichen, ohne ein Emoji zu zerteilen.</returns>
    private static string Preview(string start)
    {
        var length = 0;
        while (length < start.Length)
        {
            var next = StringInfo.GetNextTextElementLength(start.AsSpan(length));
            if (length + next > PreviewLength)
                break;
            length += next;
        }
        return start[..length];
    }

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

    /// <returns>null, wenn der Body größer als <paramref name="limit"/> ist.</returns>
    private static async Task<byte[]?> ReadAsync(Stream body, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <returns>Entweder der Wert oder die Fehlerantwort.</returns>
    private static async Task<(T? Value, IResult? Problem)> ReadJsonAsync<T>(
        Stream body, JsonOptions options, CancellationToken ct)
        where T : class
    {
        if (await ReadAsync(body, MaxJsonBytes, ct) is not { } bytes)
            return (null, TooLarge());

        try
        {
            var value = await JsonSerializer.DeserializeAsync<T>(
                new MemoryStream(bytes), options.SerializerOptions, ct);
            if (value is not null)
                return (value, null);
        }
        // Die Meldung des Parsers bleibt draußen, sie kann Teile des Inhalts nennen.
        catch (JsonException)
        {
        }

        return (null, Invalid("body", "Kein gültiges JSON mit gültigem Unicode."));
    }

    // Ohne Zeitzone angegebene Zeiten sind UTC.
    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } time => DateTime.SpecifyKind(time, DateTimeKind.Utc),
        { } time => time.ToUniversalTime(),
    };

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static IResult Invalid(string field, string message)
        => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult TitleTooLong()
        => Invalid("title", $"Erlaubt sind höchstens {MaxTitleLength} Zeichen.");

    private static IResult StorageFull() => Results.Problem(
        detail: "Je Nutzer sind höchstens 1.000 Snippets und zusammen 100 MiB Text möglich. "
            + "Bitte zuerst alte Snippets löschen.",
        statusCode: StatusCodes.Status409Conflict);

    private static IResult TooLarge() => Results.Problem(
        detail: "Ein Snippet darf höchstens 1 MiB Text enthalten.",
        statusCode: StatusCodes.Status413PayloadTooLarge);

    private static IResult UnsupportedMediaType() => Results.Problem(
        detail: $"Erlaubt sind {PlainText} und {Json}, jeweils in UTF-8; zum Ändern nur {Json}.",
        statusCode: StatusCodes.Status415UnsupportedMediaType);
}
