using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>
/// Alles, was man mit den eigenen Snippets tun kann, für Routen und MCP-Werkzeuge gleich.
/// Lehnt mit <see cref="RejectedException"/> ab.
/// </summary>
internal sealed class SnippetService(SnippetsDbContext db, ICurrentUser user, TimeProvider time)
{
    public const int MaxContentBytes = 1024 * 1024;
    public const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const int MaxTitleLength = 200;
    private const int MaxPerUser = 1000;
    private const long MaxBytesPerUser = 100 * MaxContentBytes;
    private const int PreviewLength = 200;

    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<SnippetDto> CreateAsync(CreateSnippet request, CancellationToken ct)
    {
        var now = Now;
        var expiresAt = ToUtc(request.ExpiresAt);
        // Aus JSON kann trotz des Typs auch null ankommen.
        if (string.IsNullOrEmpty(request.Content))
            throw Invalid("content", T($"The content must not be empty."));
        var size = Encoding.UTF8.GetByteCount(request.Content);
        if (size > MaxContentBytes)
            throw TooLarge();
        CheckTitle(request.Title);
        if (request.Pinned && expiresAt is not null)
            throw Invalid("expiresAt", T($"Pinned snippets do not expire."));
        CheckExpiry(expiresAt, now);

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
        if (!await TrySaveAsync(snippet, now, ct))
            throw new RejectedException(
                T($"Each user can have at most 1,000 snippets with 100 MiB of text in total. Please delete old snippets first."),
                409);
        return ToDto(snippet);
    }

    public async Task<SnippetPage> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        if (page < 1)
            throw Invalid("page", T($"The first page is 1."));
        if (pageSize is < 1 or > MaxPageSize)
            throw Invalid("pageSize", T($"1 to {MaxPageSize} are allowed."));

        var visible = db.VisibleTo(user.Id, Now);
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
        return new SnippetPage([.. items], page, pageSize, total);
    }

    public async Task<SnippetDto> GetAsync(Guid id, CancellationToken ct) => ToDto(await FindAsync(id, ct));

    public async Task<SnippetDto> LatestAsync(CancellationToken ct)
        => ToDto(await Newest(db.VisibleTo(user.Id, Now)).FirstOrDefaultAsync(ct) ?? throw RejectedException.NotFound());

    public async Task<string> ContentAsync(Guid id, CancellationToken ct)
        => await db.VisibleTo(user.Id, Now).Where(s => s.Id == id).Select(s => s.Content).FirstOrDefaultAsync(ct)
            ?? throw RejectedException.NotFound();

    public async Task<string> LatestContentAsync(CancellationToken ct)
        => await Newest(db.VisibleTo(user.Id, Now)).Select(s => s.Content).FirstOrDefaultAsync(ct)
            ?? throw RejectedException.NotFound();

    public async Task<SnippetDto> UpdateAsync(Guid id, UpdateSnippet request, CancellationToken ct)
    {
        CheckTitle(request.Title);

        var now = Now;
        var snippet = await FindAsync(id, ct);
        var pinned = snippet.ExpiresAt is null;
        var expiresAt = ToUtc(request.ExpiresAt);
        if (expiresAt is not null && (request.Pinned ?? pinned))
            throw Invalid("expiresAt", T($"Pinned snippets do not expire. To set an expiry, also send pinned=false."));
        CheckExpiry(expiresAt, now);

        if (request.Title is not null)
            snippet.Title = NullIfEmpty(request.Title);
        if (request.Pinned == true)
            snippet.ExpiresAt = null;
        else if (expiresAt is not null)
            snippet.ExpiresAt = expiresAt;
        else if (request.Pinned == false && pinned)
            snippet.ExpiresAt = now + Lifetime;

        await db.SaveChangesAsync(ct);
        return ToDto(snippet);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        if (await db.VisibleTo(user.Id, Now).Where(s => s.Id == id).ExecuteDeleteAsync(ct) == 0)
            throw RejectedException.NotFound();
    }

    public static RejectedException TooLarge() => new(T($"A snippet can contain at most 1 MiB of text."), 413);

    private async Task<Snippet> FindAsync(Guid id, CancellationToken ct)
        => await db.VisibleTo(user.Id, Now).SingleOrDefaultAsync(s => s.Id == id, ct)
            ?? throw RejectedException.NotFound();

    /// <returns>false, wenn der Nutzer damit über seiner Obergrenze läge.</returns>
    private async Task<bool> TrySaveAsync(Snippet snippet, DateTime now, CancellationToken ct)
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
            // Microsoft.Data.Sqlite 11.0.1 schneidet Text über 512 Zeichen am ersten Nullzeichen ab, Bytes nicht.
            if (snippet.Content.Contains('\0'))
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE snippets_snippets SET Content = CAST({Encoding.UTF8.GetBytes(snippet.Content)} AS TEXT) WHERE Id = {snippet.Id}", ct);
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

    private static IOrderedQueryable<Snippet> Newest(IQueryable<Snippet> snippets)
        => snippets.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id);

    private static SnippetDto ToDto(Snippet s)
        => new(s.Id, s.Title, s.Content, s.CreatedAt, s.ExpiresAt, s.ExpiresAt is null);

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

    // Ohne Zeitzone angegebene Zeiten sind UTC.
    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } time => DateTime.SpecifyKind(time, DateTimeKind.Utc),
        { } time => time.ToUniversalTime(),
    };

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static void CheckTitle(string? title)
    {
        if (title?.Length > MaxTitleLength)
            throw Invalid("title", T($"At most {MaxTitleLength} characters are allowed."));
    }

    private static void CheckExpiry(DateTime? expiresAt, DateTime now)
    {
        if (expiresAt <= now)
            throw Invalid("expiresAt", T($"The expiry must be in the future."));
    }

    private static RejectedException Invalid(string field, Text message) => new(message, field: field);
}
