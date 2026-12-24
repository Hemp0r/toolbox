using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

/// <summary>
/// Alles, was man mit den eigenen Dateien tun kann, für Routen und MCP-Werkzeuge gleich.
/// Lehnt mit <see cref="RejectedException"/> ab.
/// </summary>
internal sealed class FileService(
    DateienDbContext db,
    ICurrentUser user,
    TimeProvider time,
    FileStore store,
    FileSettings settings,
    [FromKeyedServices("dateien")] Func<string, long> freeBytes)
{
    /// <summary>Unter den 30 MB, ab denen ASP.NET Core selbst ablehnt, und unter den 32 MB aus unserer nginx-Anleitung.</summary>
    public const int MaxPartBytes = 25_000_000;

    private const int MaxNameLength = 255;
    private const int MaxPerUser = 1000;
    // Auf derselben Platte liegt meist auch die Datenbank.
    private const long KeepFree = 1_000_000_000;

    private static readonly TimeSpan UploadLifetime = TimeSpan.FromHours(24);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<FileDto> CreateAsync(CreateFile request, CancellationToken ct)
    {
        var name = CleanName(request.Name);
        if (request.Size < 0)
            throw new RejectedException("Die Größe darf nicht negativ sein.", field: "size");
        if (request.Size > settings.MaxFileBytes)
            throw new RejectedException($"Eine Datei darf höchstens {Text(settings.MaxFileBytes)} groß sein.", 413);

        var now = Now;
        var file = new StoredFile
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            Name = name,
            Size = request.Size,
            CreatedAt = now,
            ExpiresAt = now + (request.Size == 0 ? TimeSpan.FromDays(settings.Days) : UploadLifetime),
        };

        // Sperrt SQLite von Anfang an zum Schreiben: gleichzeitige Anfragen prüfen nacheinander.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await Own().CountAsync(ct) >= MaxPerUser
            || await Own().SumAsync(f => f.Size, ct) + file.Size > settings.MaxUserBytes)
            throw new RejectedException(
                $"Je Nutzer sind höchstens {MaxPerUser} Dateien und zusammen {Text(settings.MaxUserBytes)} möglich. "
                    + "Bitte zuerst alte löschen. Abgebrochene Uploads zählen bis zu 24 Stunden mit.",
                409);
        // Was andere schon angekündigt haben, ist auch vergeben.
        var promised = await db.Files.Where(f => f.ExpiresAt > now).SumAsync(f => f.Size - f.Received, ct);
        if (freeBytes(settings.Directory) - promised - file.Size < KeepFree)
            throw new RejectedException("Auf dem Server ist nicht genug Platz für diese Datei.", 507);

        store.Create(file.Id);
        db.Files.Add(file);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(file);
    }

    /// <summary>Hängt einen Teil an. Er zählt erst, wenn er ganz angekommen ist.</summary>
    public async Task<FileDto> AppendAsync(Guid id, long offset, long? length, Stream part, CancellationToken ct)
    {
        using var writing = store.TryLock(id)
            ?? throw new RejectedException("In diese Datei wird gerade schon geschrieben.", 409);
        var file = await FindAsync(id, ct);
        if (offset != file.Received || file.Received == file.Size)
            throw new RejectedException($"Von dieser Datei sind schon {file.Received} Bytes da.", 409);

        if (length > MaxPartBytes)
            throw TooLarge();
        var missing = file.Size - offset;
        var written = await store.WriteAsync(id, offset, Math.Min(missing, MaxPartBytes), part, ct)
            ?? throw (missing > MaxPartBytes
                ? TooLarge()
                : new RejectedException("Es kamen mehr Bytes als angekündigt."));
        if (written == 0)
            throw new RejectedException("Der Teil ist leer.");

        file.Received += written;
        if (file.Received == file.Size)
            file.ExpiresAt = Now.AddDays(settings.Days);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Inzwischen gelöscht.
            throw RejectedException.NotFound();
        }
        return ToDto(file);
    }

    /// <summary>Nur fertige Dateien, neueste zuerst.</summary>
    public async Task<FileList> ListAsync(CancellationToken ct)
    {
        var files = await Own().OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id).ToListAsync(ct);
        return new FileList(
            [.. files.Where(IsComplete).Select(ToDto)],
            files.Sum(f => f.Size), settings.MaxUserBytes, settings.MaxFileBytes, settings.Days);
    }

    public async Task<FileDto> GetAsync(Guid id, CancellationToken ct) => ToDto(await FindAsync(id, ct));

    public async Task<(StoredFile File, FileStream Content)> OpenAsync(Guid id, CancellationToken ct)
    {
        var file = await FindAsync(id, ct);
        return IsComplete(file) ? (file, store.OpenRead(id)) : throw RejectedException.NotFound();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        if (await Own().Where(f => f.Id == id).ExecuteDeleteAsync(ct) == 0)
            throw RejectedException.NotFound();
        store.Delete(id);
    }

    /// <summary>Jede Abfrage geht hierüber, damit niemand fremde oder abgelaufene Dateien sieht.</summary>
    private IQueryable<StoredFile> Own()
    {
        var now = Now;
        return db.Files.Where(f => f.UserId == user.Id && f.ExpiresAt > now);
    }

    private async Task<StoredFile> FindAsync(Guid id, CancellationToken ct)
        => await Own().SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw RejectedException.NotFound();

    private static bool IsComplete(StoredFile file) => file.Received == file.Size;

    private static FileDto ToDto(StoredFile f) => new(f.Id, f.Name, f.Size, f.Received, f.CreatedAt, f.ExpiresAt);

    // Nur der Name zählt, ein mitgeschickter Pfad nicht. Aus JSON kann trotz des Typs auch null ankommen.
    private static string CleanName(string? name)
    {
        name = (name ?? "").Split('/', '\\')[^1].Trim();
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
            throw new RejectedException(
                $"Der Dateiname braucht 1 bis {MaxNameLength} Zeichen ohne Steuerzeichen.", field: "name");
        return name;
    }

    private static RejectedException TooLarge() => new("Ein Teil darf höchstens 25 MB groß sein.", 413);

    private static string Text(long bytes)
        => bytes % (1L << 30) == 0 ? $"{bytes >> 30} GB" : $"{bytes >> 20} MB";
}
