namespace Toolbox.Dateien;

/// <summary>Eine Datei; ihr Inhalt liegt im <see cref="FileStore"/>.</summary>
public class StoredFile
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Name { get; set; }

    /// <summary>Die angekündigte Größe in Bytes.</summary>
    public long Size { get; set; }

    /// <summary>So viele Bytes sind da. Fertig ist die Datei bei <see cref="Size"/>.</summary>
    public long Received { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public sealed record CreateFile(string Name, long Size);

public sealed record FileDto(Guid Id, string Name, long Size, long Received, DateTime CreatedAt, DateTime ExpiresAt);

/// <param name="UsedBytes">Zählt auch angefangene Uploads mit ihrer ganzen Größe.</param>
public sealed record FileList(FileDto[] Items, long UsedBytes, long MaxUserBytes, long MaxFileBytes, int Days);
