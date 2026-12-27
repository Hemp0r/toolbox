namespace Toolbox.Snippets;

public class Snippet
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Content { get; set; }

    /// <summary>Bytes des Inhalts in UTF-8.</summary>
    public long Size { get; set; }

    public string? Title { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>null = angepinnt.</summary>
    public DateTime? ExpiresAt { get; set; }
}

public sealed record CreateSnippet(string Content, string? Title, bool Pinned, DateTime? ExpiresAt);

/// <summary>Ein fehlendes Feld bleibt unverändert, ein leerer Titel entfernt ihn.</summary>
public sealed record UpdateSnippet(string? Title, bool? Pinned, DateTime? ExpiresAt);

public sealed record SnippetDto(
    Guid Id, string? Title, string Content, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);

public sealed record SnippetListItem(
    Guid Id, string? Title, string Preview, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);

public sealed record SnippetPage(SnippetListItem[] Items, int Page, int PageSize, int Total);
