using System.ComponentModel;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>Was KI-Agenten mit Snippets tun können.</summary>
internal static class SnippetTools
{
    private const string IdText = "ID des Snippets aus snippets_list";
    private const string ExpiryText = "Ablauf in UTC, z. B. 2027-01-31T12:00:00Z";

    public static void MapSnippetTools(this ModuleTools tools)
    {
        tools.Read("snippets_list",
            "Listet die Textschnipsel des Nutzers, neueste zuerst. Zeigt nur die ersten 200 Zeichen; "
                + "den ganzen Text liefert snippets_get.",
            (SnippetService snippets, CancellationToken ct,
                [Description("Seite, die erste ist 1")] int page = 1,
                [Description("Einträge je Seite, 1 bis 200")] int pageSize = SnippetService.DefaultPageSize)
                => snippets.ListAsync(page, pageSize, ct));

        tools.Read("snippets_get", "Liefert ein Snippet mit ganzem Text.",
            ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct)
                => snippets.GetAsync(id, ct));

        tools.Read("snippets_latest", "Liefert das neueste Snippet mit ganzem Text.",
            (SnippetService snippets, CancellationToken ct) => snippets.LatestAsync(ct));

        tools.Write("snippets_create",
            "Legt ein Snippet an, höchstens 1 MiB Text. Es läuft nach 7 Tagen ab, außer es ist angepinnt oder hat "
                + "einen eigenen Ablauf. Keine Passwörter: der Text liegt unverschlüsselt in der Datenbank.",
            ([Description("Der Text")] string content, SnippetService snippets, CancellationToken ct,
                [Description("Titel, höchstens 200 Zeichen")] string? title = null,
                [Description("Läuft nie ab; geht nicht zusammen mit expiresAt")] bool pinned = false,
                [Description(ExpiryText)] DateTime? expiresAt = null)
                => snippets.CreateAsync(new CreateSnippet(content, title, pinned, expiresAt), ct));

        tools.Write("snippets_update",
            "Ändert Titel, Ablauf oder Pin eines Snippets, nicht den Text. Ein fehlendes Feld bleibt unverändert.",
            ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct,
                [Description("Neuer Titel; ein leerer Text entfernt ihn")] string? title = null,
                [Description("true: läuft nie ab; false: läuft nach 7 Tagen ab")] bool? pinned = null,
                [Description(ExpiryText)] DateTime? expiresAt = null)
                => snippets.UpdateAsync(id, new UpdateSnippet(title, pinned, expiresAt), ct));

        tools.Write("snippets_delete", "Löscht ein Snippet endgültig.",
            async ([Description(IdText)] Guid id, SnippetService snippets, CancellationToken ct) =>
            {
                await snippets.DeleteAsync(id, ct);
                return "Gelöscht.";
            },
            destructive: true);
    }
}
