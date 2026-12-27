using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Client;

/// <param name="Admin">Darf Module und Rechte verwalten.</param>
/// <param name="Setup">Darf die Einrichtung abschließen, die noch aussteht.</param>
/// <param name="Updates">Für wie viele Module es ein Update gibt. Nur für Admins im Browser, sonst 0.</param>
public sealed record Me(Guid Id, string Name, bool Admin = false, bool Setup = false, int Updates = 0);

/// <param name="Everyone">Alle dürfen es benutzen; die Listen bleiben für später gespeichert.</param>
/// <param name="Roles">Wer welche Rolle hat, je ID. null, wenn das Modul keine kennt; beim Speichern: unverändert.</param>
public sealed record ModuleRules(
    bool Enabled, bool Everyone, IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, RoleRules>? Roles = null);

/// <summary>Wer eine Rolle hat. Zugriff auf das Modul gibt sie nicht.</summary>
public sealed record RoleRules(IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups);

public sealed record ModuleRole(string Id, string Name, string Description);

[JsonConverter(typeof(PackageSourceConverter))]
public enum PackageSource
{
    Image,
    Upload,
    Catalog,

    /// <summary>Aus einem fremden Repository.</summary>
    Community,
}

internal sealed class PackageSourceConverter()
    : JsonStringEnumConverter<PackageSource>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

/// <param name="Address">Nur bei Community.</param>
public sealed record PackageOrigin(
    PackageSource Source, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Address = null);

/// <summary>Daten eines entfernten Moduls, die ein neues mit derselben ID bekäme.</summary>
/// <param name="From">null: Der Server weiß nicht, von wem.</param>
public sealed record TakenData(PackageOrigin? From);

/// <summary>Ein Weg, der ohne Anmeldung erreichbar ist.</summary>
/// <param name="MaxBytes">So viel darf jeder dorthin schicken.</param>
public sealed record PublicWay(string Method, string Path, int MaxBytes);

public sealed record PackageDownload(string Name, string Host, long Size);

/// <summary>Was ein Paket will, bevor es jemand bestätigt. Alle Texte darin stammen von seinem Autor.</summary>
/// <param name="Content">Prüfsumme; damit bestätigt der Admin genau dieses Paket.</param>
/// <param name="Installed">Die Version, die es ersetzt; null, wenn das Modul noch nicht installiert ist.</param>
/// <param name="NewRights">Davon neu gegenüber dem installierten.</param>
/// <param name="Error">Warum es sich nicht einspielen lässt.</param>
/// <param name="Address">Bei Community, von wo.</param>
/// <param name="TakesOver">Daten von jemand anderem, die es bekäme.</param>
/// <param name="Public">Wege ohne Anmeldung.</param>
/// <param name="NewPublic">Davon neu oder mit höherer Grenze gegenüber dem installierten. Dann steht auch "public" in <paramref name="NewRights"/>.</param>
public sealed record PackagePreview(
    string Id, string Name, string Description, string Version, PackageSource Source, string Content, string? Installed,
    IReadOnlyList<string> Rights, IReadOnlyList<PackageDownload> Downloads, IReadOnlyList<ModuleRole> Roles,
    IReadOnlyList<string> NewRights, IReadOnlyList<PackageDownload> NewDownloads, string? Error,
    string? Address = null, TakenData? TakesOver = null,
    IReadOnlyList<PublicWay>? Public = null, IReadOnlyList<PublicWay>? NewPublic = null);

/// <param name="Previous">Dahin geht es zurück; null, wenn das nicht geht.</param>
/// <param name="Available">Eine neuere Version aus dem Image.</param>
/// <param name="Address">Bei Community, von wo.</param>
/// <param name="HasUpdates">false: Seine Adresse ist nicht mehr eingetragen, oder der Betreiber lässt sie nicht zu.</param>
public sealed record InstalledPackage(
    string Name, string? Version, PackageSource Source, string? Previous, PackagePreview? Available,
    IReadOnlyList<string> Rights, IReadOnlyList<ModuleRole> Roles, string? Address = null, bool HasUpdates = true);

/// <param name="Pending">Neu und noch nicht eingerichtet. KI-Agenten sehen seine Werkzeuge noch nicht.</param>
/// <param name="Package">null, wenn das Modul fest zur Toolbox gehört.</param>
public sealed record ManagedModule(
    string Id, bool Active, string? Error, ModuleRules Rules, bool Pending = false, InstalledPackage? Package = null);

/// <summary>Ein entferntes Modul, dessen Daten und Regeln noch da sind.</summary>
public sealed record ModuleLeftover(string Id, long Size, ModuleRules Rules);

/// <summary>Was der Server bei Modulen im eigenen Prozess absperren kann.</summary>
public sealed record ModuleProtection(bool Files, bool Network, bool Signals);

[JsonConverter(typeof(InstallStepConverter))]
public enum InstallStep
{
    Preparing,
    Downloading,
    Waiting,
    BackingUp,
    Migrating,
    Starting,
}

internal sealed class InstallStepConverter()
    : JsonStringEnumConverter<InstallStep>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

/// <param name="Version">null beim Entfernen.</param>
/// <param name="Error">Warum es nicht ging.</param>
public sealed record InstallJob(string ModuleId, string? Version, InstallStep Step, string? Error, bool Done);

public sealed record KnownUser(Guid Id, string Name, bool Disabled);

/// <param name="Groups">Alle, die bei Nutzern oder Modulen vorkommen.</param>
/// <param name="GroupsEnabled">Ob die Toolbox Gruppen aus Authelia liest. Sonst wirken sie nicht.</param>
/// <param name="Contract">Diese Version des Vertrags versteht die Toolbox.</param>
/// <param name="AllowUpload">Ob Admins eigene Pakete hochladen dürfen.</param>
/// <param name="Installable">Pakete im Image, die noch nicht installiert sind.</param>
/// <param name="Job">Der laufende oder letzte Auftrag seit dem Start der Toolbox.</param>
/// <param name="Catalog">Der Katalog der Toolbox und die eingetragenen Repositories.</param>
public sealed record ModuleOverview(
    IReadOnlyList<ManagedModule> Modules, IReadOnlyList<KnownUser> Users, IReadOnlyList<string> Groups, bool GroupsEnabled,
    string Contract, ModuleProtection Protection, bool AllowUpload, IReadOnlyList<PackagePreview> Installable,
    IReadOnlyList<ModuleLeftover> Leftovers, InstallJob? Job, CatalogView Catalog);

/// <summary>Was die Quellen gerade anbieten. Alle Texte der Angebote stammen von ihren Autoren.</summary>
/// <param name="AllowCommunity">Ob Admins Adressen eintragen dürfen. Schon eingetragene stehen sonst trotzdem da.</param>
/// <param name="Offers">Neues und Updates, nach Namen. Was schon aktuell ist oder genauso im Image liegt, fehlt.</param>
/// <param name="Load">Das Paket, das sich gerade ein Admin ansieht.</param>
/// <param name="Error">Warum sich die eingetragenen Adressen nicht lesen lassen.</param>
public sealed record CatalogView(
    bool AllowCommunity, IReadOnlyList<SourceView> Sources, IReadOnlyList<CatalogOffer> Offers, CatalogLoad? Load, string? Error);

/// <param name="Address">null: der Katalog der Toolbox.</param>
/// <param name="Home">Der Server lag beim Eintragen im Heimnetz.</param>
/// <param name="FetchedAt">Wann die Quelle zuletzt geantwortet hat.</param>
/// <param name="Error">Warum sie zuletzt nicht zu erreichen war. Ihre Angebote sind dann die von davor.</param>
/// <param name="Problems">Je weggelassenem Eintrag ein Satz mit dem Grund.</param>
/// <param name="Offers">Die Namen aller Module dort.</param>
public sealed record SourceView(
    string? Address, bool Home, string Title, DateTimeOffset? FetchedAt, string? Error, IReadOnlyList<string> Problems,
    IReadOnlyList<string> Offers);

/// <summary>Durch ID und Adresse eindeutig.</summary>
/// <param name="Address">null: aus dem Katalog der Toolbox.</param>
/// <param name="Version">null, wenn hier keine davon geht. Dann sagt <paramref name="Note"/>, warum.</param>
/// <param name="Installed">Die Version, die es ersetzt; null, wenn es keine ersetzt.</param>
public sealed record CatalogOffer(
    string Id, string Name, string Description, string? Address, string? Version, long Size, string? Installed, string? Note);

/// <param name="Package">Geprüft und bereit zum Bestätigen; null, solange es lädt oder nach einem Fehler.</param>
public sealed record CatalogLoad(
    string Id, string? Address, string Version, long Received, long Size, string? Error, PackagePreview? Package);

/// <summary>Ein angefangenes Paket.</summary>
public sealed record CreatedPackageUpload(Guid Id);

/// <param name="Error">Warum das Modul nicht läuft. Die Toolbox nennt das nur einer Browser-Sitzung.</param>
/// <param name="Name">Nur bei installierten Modulen, ebenso die Version. Er stammt vom Autor.</param>
/// <param name="HasPage">Ob das Modul eine eigene Webseite mitbringt.</param>
public sealed record ModuleInfo(
    string Id, bool Active, string? Error = null, string? Name = null, bool HasPage = false, string? Version = null);

/// <summary>Was der Rahmen braucht, um die Webseite eines Moduls zu zeigen.</summary>
/// <param name="Url">Mit einem Ticket, das mit der Sitzung endet, spätestens nach 8 Stunden.</param>
/// <param name="Roles">Die Rollen des Nutzers in diesem Modul, nur für die Anzeige.</param>
public sealed record ModulePage(
    string Name, string Version, string Url, Guid UserId, string UserName, IReadOnlyList<string> Roles);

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
