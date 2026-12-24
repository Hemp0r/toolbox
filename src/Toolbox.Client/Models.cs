using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Client;

public sealed record Me(Guid Id, string Name);

/// <param name="Error">Warum das Modul nicht läuft. Die Toolbox nennt das nur einer Browser-Sitzung.</param>
public sealed record ModuleInfo(string Id, bool Active, string? Error = null);

/// <param name="ExpiresAt">null = angepinnt.</param>
public sealed record Snippet(
    Guid Id, string? Title, string Content, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, bool Pinned);

/// <param name="Preview">Höchstens die ersten 200 Zeichen des Inhalts.</param>
/// <param name="ExpiresAt">null = angepinnt.</param>
public sealed record SnippetListItem(
    Guid Id, string? Title, string Preview, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, bool Pinned);

/// <param name="Total">Alle Snippets, nicht nur die dieser Seite.</param>
public sealed record SnippetPage(IReadOnlyList<SnippetListItem> Items, int Page, int PageSize, int Total);

/// <param name="Received">So viele Bytes sind auf dem Server; fertig ist die Datei bei <paramref name="Size"/>.</param>
public sealed record StoredFile(
    Guid Id, string Name, long Size, long Received, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <param name="Items">Nur fertige Dateien, neueste zuerst.</param>
/// <param name="UsedBytes">Zählt auch angefangene Uploads mit.</param>
/// <param name="Days">So lange bleibt eine Datei liegen.</param>
public sealed record StoredFiles(
    IReadOnlyList<StoredFile> Items, long UsedBytes, long MaxUserBytes, long MaxFileBytes, int Days);

/// <summary>Wofür ein Token gilt: für Skripte und die Desktop-App oder für KI-Agenten, nie für beides.</summary>
[JsonConverter(typeof(TokenAccessConverter))]
public enum TokenAccess
{
    Api,
    AgentRead,
    AgentWrite,
}

internal sealed class TokenAccessConverter()
    : JsonStringEnumConverter<TokenAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

public sealed record TokenInfo(
    Guid Id, string Name, IReadOnlyList<string> Modules, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt,
    TokenAccess Access);

/// <param name="Port">Der eigene Port für KI-Agenten, nur im Heimnetz erreichbar.</param>
public sealed record McpInfo(bool Enabled, int Port);

/// <summary>Enthält das Token zum einzigen Mal im Klartext.</summary>
public sealed record CreatedToken(Guid Id, string Token, DateTimeOffset ExpiresAt)
{
    // Sonst stünde das Token in jedem Log, in dem der Wert landet.
    public override string ToString() => $"{nameof(CreatedToken)} {Id}";
}

/// <summary>Der Einmalcode, mit dem die Desktop-App ihr Token abholt.</summary>
public sealed record ConnectCode(string Code)
{
    public override string ToString() => nameof(ConnectCode);
}
