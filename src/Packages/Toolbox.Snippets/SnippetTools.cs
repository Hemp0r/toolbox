using System.ComponentModel;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>Was KI-Agenten mit Snippets tun können.</summary>
internal static class SnippetTools
{
    private const string IdText = "ID of the snippet from snippets_list";
    private const string ExpiryText = "Expiry in UTC, e.g. 2027-01-31T12:00:00Z";

    public static void MapSnippetTools(this ModuleTools tools)
    {
        tools.Read("snippets_list",
            "Lists the user's text snippets, newest first. Shows only the first 200 characters; snippets_get returns the whole text.",
            (SnippetService snippets, CancellationToken ct,
                [Description("Page, the first one is 1")] int page = 1,
                [Description("Entries per page, 1 to 200")] int pageSize = SnippetService.DefaultPageSize)
                => snippets.ListAsync(page, pageSize, ct));

        tools.Read("snippets_get", "Returns one snippet with its whole text.",
            ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct)
                => snippets.GetAsync(id, ct));

        tools.Read("snippets_latest", "Returns the newest snippet with its whole text.",
            (SnippetService snippets, CancellationToken ct) => snippets.LatestAsync(ct));

        tools.Write("snippets_create",
            "Creates a snippet with at most 1 MiB of text. It expires after 7 days unless it is pinned or has its own expiry. No passwords: the text is stored unencrypted in the database.",
            ([Description("The text")] string content, SnippetService snippets, CancellationToken ct,
                [Description("Title, at most 200 characters")] string? title = null,
                [Description("Never expires; cannot be combined with expiresAt")] bool pinned = false,
                [Description(ExpiryText)] DateTime? expiresAt = null)
                => snippets.CreateAsync(new CreateSnippet(content, title, pinned, expiresAt), ct));

        tools.Write("snippets_update",
            "Changes title, expiry or pin of a snippet, not the text. A missing field stays unchanged.",
            ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct,
                [Description("New title; an empty text removes it")] string? title = null,
                [Description("true: never expires; false: expires after 7 days")] bool? pinned = null,
                [Description(ExpiryText)] DateTime? expiresAt = null)
                => snippets.UpdateAsync(id, new UpdateSnippet(title, pinned, expiresAt), ct));

        tools.Write("snippets_delete", "Deletes a snippet permanently.",
            async ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct) =>
            {
                await snippets.DeleteAsync(id, ct);
                return T($"Deleted.");
            },
            destructive: true);
    }
}
