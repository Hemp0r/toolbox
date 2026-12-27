using System.Text.Json;
using System.Text.RegularExpressions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Packages;

public sealed record ModuleRole(string Id, Text Name, Text Description);

/// <param name="Arch">"amd64" oder "arm64".</param>
public sealed record ModuleDownload(string Name, string Arch, Uri Url, string Sha256, long Size);

/// <summary>Der geprüfte Inhalt von module.json.</summary>
public sealed partial record ModuleManifest
{
    public const string FileName = "module.json";

    /// <summary>Hier liegen die Programme eines Pakets, nur sie sind ausführbar.</summary>
    public const string ProgramFolder = "bin";

    private const int MaxBytes = 256 * 1024;
    private const int MaxRoles = 20;
    private const long MaxDownloadBytes = 200L << 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Pflichtfelder prüft Check, damit die Meldung das Feld nennt.
        RespectNullableAnnotations = false,
        RespectRequiredConstructorParameters = false,
    };

    private ModuleManifest()
    {
    }

    public required ContractVersion Contract { get; init; }
    public required string Id { get; init; }
    public required Text Name { get; init; }
    public required Text Description { get; init; }
    public required Version Version { get; init; }

    /// <summary>null: läuft überall.</summary>
    public string? Arch { get; init; }

    /// <summary>DLL im Wurzelverzeichnis; null: das Modul hat keinen Prozess.</summary>
    public string? Run { get; init; }

    /// <summary>Startdatei der Seite, immer in einem Unterordner; null: das Modul hat keine Seite.</summary>
    public string? Page { get; init; }

    /// <summary>null: Das Modul speichert nichts.</summary>
    public int? DataVersion { get; init; }

    /// <summary>null: Es gibt nichts aufzuräumen.</summary>
    public int? CleanupHours { get; init; }

    public required IReadOnlyList<string> Rights { get; init; }
    public required IReadOnlyList<ModuleRole> Roles { get; init; }
    public required IReadOnlyList<ModuleDownload> Downloads { get; init; }

    /// <summary>Das Modul darf Verbindungen nach außen aufbauen.</summary>
    public bool Network => Rights.Contains("network");

    /// <summary>Was auf diesem Server nachgeladen wird.</summary>
    internal IEnumerable<ModuleDownload> OwnDownloads => Downloads.Where(download => download.Arch == InstalledModules.Arch);

    /// <summary>Rechte, die <paramref name="before"/> noch nicht hatte.</summary>
    internal IEnumerable<string> NewRights(ModuleManifest? before) => Rights.Except(before?.Rights ?? []);

    /// <summary>Downloads, die <paramref name="before"/> noch nicht hatte, auch solche mit neuem Inhalt.</summary>
    internal IEnumerable<ModuleDownload> NewDownloads(ModuleManifest? before) => OwnDownloads.Except(before?.Downloads ?? []);

    /// <param name="installed">Das Paket ist schon installiert. Nur dann gilt der Vorläufer 1.1 noch.</param>
    /// <exception cref="PackageException">Die Datei ist nicht in Ordnung oder braucht einen anderen Kern.</exception>
    public static ModuleManifest Parse(ReadOnlyMemory<byte> json, bool installed = false)
    {
        if (json.Length > MaxBytes)
            throw new PackageException(T($"{FileName} is larger than 256 KB."));
        try
        {
            // Zuerst: Ein neuerer Vertrag kennt Felder, die hier sonst als Fehler im Paket erschienen.
            var contract = ReadContract(json);
            // VORLÄUFER 1.1: 1.0 enthält alles aus dem früheren 1.1. Ohne das wäre ein installiertes Snippets 1.1.0 defekt und bekäme
            // kein Update. Wann es wegfällt, steht unter „Rückkehr zu 1.0“ in docs/superpowers/specs/2026-12-27-modul-vertrag-1-design.md.
            if (installed && contract == new ContractVersion(1, 1))
                contract = new ContractVersion(1, 0);
            if (!ContractVersion.Current.Supports(contract))
                throw new PackageException(
                    T($"The module needs contract {contract}, this Toolbox has {ContractVersion.Current}."));
            var raw = JsonSerializer.Deserialize<Raw>(json.Span, Json)!;
            RefuseNull(json);
            return Check(raw, contract);
        }
        catch (JsonException ex)
        {
            throw new PackageException(T($"{FileName} is invalid{FieldOf(ex)}."), ex);
        }
        catch (InvalidOperationException ex)
        {
            // Text mit einem halben Zeichen wie "\ud800".
            throw new PackageException(T($"{FileName} is invalid."), ex);
        }
    }

    private static ContractVersion ReadContract(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new PackageException(T($"{FileName} must be a JSON object."));
        return document.RootElement.TryGetProperty("contract", out var value)
            && value.ValueKind == JsonValueKind.String
            && ContractVersion.TryParse(value.GetString(), out var contract)
                ? contract
                : throw Invalid("contract", T($"a version such as \"1.0\" is expected"));
    }

    /// <summary>Im eingelesenen Objekt sähe null aus wie ein fehlendes Feld, und das hat eine Bedeutung.</summary>
    private static void RefuseNull(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var field in document.RootElement.EnumerateObject())
            if (field.Value.ValueKind == JsonValueKind.Null)
                throw Invalid(field.Name, T($"null is not allowed, leave the field out instead"));
    }

    private static ModuleManifest Check(Raw raw, ContractVersion contract)
    {
        if (raw.Id is null || raw.Id.Length > 32 || !ModuleCatalog.IsValidId(raw.Id))
            throw Invalid("id", T($"allowed are a-z and 0-9, starting with a letter, at most 32 characters, and no ID used by Toolbox itself"));
        if (!IsText(raw.Name, 40))
            throw Invalid("name", T($"1 to 40 characters are expected"));
        if (!IsText(raw.Description, 200))
            throw Invalid("description", T($"1 to 200 characters are expected"));
        if (raw.Version is null || !ValidVersion().IsMatch(raw.Version))
            throw Invalid("version", T($"three numbers such as \"1.4.0\" are expected"));
        if (raw.Arch is not null && !IsArch(raw.Arch))
            throw Invalid("arch", T($"\"amd64\" and \"arm64\" are allowed"));
        if (raw.Run is not null && !ValidRun().IsMatch(raw.Run))
            throw Invalid("run", T($"the name of a DLL in the root folder of the package is expected"));
        if (raw.Page is not null && !IsPage(raw.Page))
            throw Invalid("page", T($"an .html file in a subfolder other than \"bin\" is expected"));
        if (raw.Run is null && raw.Page is null)
            throw new PackageException(T($"In {FileName}, \"run\" and \"page\" are missing. Every module needs one of them."));
        if (raw.DataVersion is { } data && (data < 1 || raw.Run is null))
            throw Invalid("dataVersion", T($"a whole number from 1 is expected, and only together with \"run\""));
        if (raw.CleanupHours is { } hours && (hours is < 1 or > 168 || raw.Run is null))
            throw Invalid("cleanupHours", T($"1 to 168 hours are expected, and only together with \"run\""));
        if (raw.Rights is null || raw.Rights.Any(right => right != "network") || raw.Rights.Length > 1)
            throw Invalid("rights", T($"only \"network\" is allowed, and only once"));

        CheckTranslations(raw);

        return new ModuleManifest
        {
            Contract = contract,
            Id = raw.Id,
            Name = Translate(raw, raw.Name!, translation => translation.Name),
            Description = Translate(raw, raw.Description!, translation => translation.Description),
            Version = Version.Parse(raw.Version),
            Arch = raw.Arch,
            Run = raw.Run,
            Page = raw.Page,
            DataVersion = raw.DataVersion,
            CleanupHours = raw.CleanupHours,
            Rights = raw.Rights,
            Roles = CheckRoles(raw),
            Downloads = CheckDownloads(raw.Downloads),
        };
    }

    private static List<ModuleRole> CheckRoles(Raw raw)
    {
        var roles = raw.Roles;
        if (roles is null || roles.Length > MaxRoles)
            throw Invalid("roles", T($"at most {MaxRoles} roles"));
        var result = new List<ModuleRole>();
        foreach (var role in roles)
        {
            if (role?.Id is null || role.Id.Length > 32 || !ValidRole().IsMatch(role.Id)
                || !IsText(role.Name, 40) || !IsText(role.Description, 200))
                throw Invalid("roles", T($"every role needs \"id\" (a-z and 0-9, at most 32 characters), \"name\" and \"description\""));
            if (result.Any(r => r.Id == role.Id))
                throw Invalid("roles", T($"the role \"{role.Id}\" is listed twice"));
            result.Add(new ModuleRole(
                role.Id,
                Translate(raw, role.Name!, translation => translation.Roles?.GetValueOrDefault(role.Id)?.Name),
                Translate(raw, role.Description!, translation => translation.Roles?.GetValueOrDefault(role.Id)?.Description)));
        }
        return result;
    }

    /// <summary>Jeder Teil darf fehlen. Für den Rest gilt dasselbe wie für das Original.</summary>
    private static void CheckTranslations(Raw raw)
    {
        if (raw.Translations is null)
            return;
        foreach (var (language, translation) in raw.Translations)
        {
            if (translation is null || translation.Name is not null && !IsText(translation.Name, 40)
                || translation.Description is not null && !IsText(translation.Description, 200))
                throw Invalid("translations", T($"in \"{language}\", \"name\" has 1 to 40 characters and \"description\" 1 to 200"));
            foreach (var (id, role) in translation.Roles ?? [])
            {
                if (raw.Roles?.Any(known => known?.Id == id) is not true)
                    throw Invalid("translations", T($"in \"{language}\", there is no role \"{id}\""));
                if (role is null || role.Name is not null && !IsText(role.Name, 40)
                    || role.Description is not null && !IsText(role.Description, 200))
                    throw Invalid("translations", T($"in \"{language}\", \"name\" has 1 to 40 characters and \"description\" 1 to 200"));
            }
        }
    }

    private static Text Translate(Raw raw, string original, Func<RawTranslation, string?> part)
        => Text.Translated(original, (raw.Translations ?? []).Select(entry => (entry.Key, Value: part(entry.Value!)))
            .Where(entry => entry.Value is not null).ToDictionary(entry => entry.Key, entry => entry.Value!));

    private static List<ModuleDownload> CheckDownloads(RawDownload?[]? downloads)
    {
        if (downloads is null)
            throw Invalid("downloads", T($"a list is expected"));
        var result = new List<ModuleDownload>();
        foreach (var download in downloads)
        {
            if (download?.Name is null || !ValidDownload().IsMatch(download.Name))
                throw Invalid("downloads", T($"\"name\" may only contain a-z, 0-9 and \"-\", at most 32 characters"));
            if (download.Arch is null || !IsArch(download.Arch))
                throw Invalid("downloads", T($"\"arch\" is \"amd64\" or \"arm64\""));
            if (!Uri.TryCreate(download.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw Invalid("downloads", T($"\"url\" must start with https"));
            if (!IsHash(download.Sha256))
                throw Invalid("downloads", T($"\"sha256\" has 64 characters out of 0-9 and a-f"));
            if (download.Size is null or < 1 or > MaxDownloadBytes)
                throw Invalid("downloads", T($"\"size\" is between 1 byte and 200 MB"));
            if (result.Any(d => d.Name == download.Name && d.Arch == download.Arch))
                throw Invalid("downloads", T($"\"{download.Name}\" is listed twice for {download.Arch}"));
            result.Add(new ModuleDownload(
                download.Name, download.Arch, url, download.Sha256!.ToLowerInvariant(), download.Size.Value));
        }
        return result;
    }

    internal static bool IsText(string? text, int max)
        => !string.IsNullOrWhiteSpace(text) && text.Length <= max && !text.Any(char.IsControl);

    internal static bool IsArch(string arch) => arch is "amd64" or "arm64";

    // Neben "page" liefert der Kern alles aus. Lägen dort auch die Programme, kämen sie mit.
    private static bool IsPage(string page)
        => PackagePath.IsValid(page)
            && page.EndsWith(".html", StringComparison.Ordinal)
            && page.Split('/') is [var first, _, ..]
            && !first.Equals(ProgramFolder, StringComparison.OrdinalIgnoreCase);

    private static PackageException Invalid(string field, Text expected)
        => new(T($"In {FileName}, \"{field}\" is invalid: {expected}."));

    /// <summary>Der Name des Feldes aus der Fehlermeldung, ohne ihren übrigen englischen Text.</summary>
    private static Text? FieldOf(JsonException ex)
    {
        if (UnknownField().Match(ex.Message) is { Success: true } unknown)
            return T($": the field \"{unknown.Groups[1].Value}\" is unknown");
        if (DuplicateField().Match(ex.Message) is { Success: true } duplicate)
            return T($": the field \"{duplicate.Groups[1].Value}\" appears twice");
        return FirstOfPath().Match(ex.Path ?? "") is { Success: true } path
            ? T($": the field \"{path.Groups[1].Value}\" has the wrong type")
            : ex.LineNumber is { } line ? T($", line {line + 1}") : null;
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})(\.(0|[1-9][0-9]{0,5})){2}\z")]
    private static partial Regex ValidVersion();

    internal static bool IsVersion(string? text) => text is not null && ValidVersion().IsMatch(text);

    internal static bool IsHash(string? text) => text is not null && ValidHash().IsMatch(text);

    // Beginnt mit einem Buchstaben oder einer Ziffer, sonst läse "dotnet" den Namen als Option.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\.dll\z")]
    private static partial Regex ValidRun();

    [GeneratedRegex(@"^[a-z][a-z0-9]*\z")]
    private static partial Regex ValidRole();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,31}\z")]
    private static partial Regex ValidDownload();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z")]
    private static partial Regex ValidHash();

    [GeneratedRegex("^The JSON property '([^']{1,60})' could not be mapped")]
    private static partial Regex UnknownField();

    [GeneratedRegex("^Duplicate property '([^']{1,60})'")]
    private static partial Regex DuplicateField();

    [GeneratedRegex(@"^\$\.([A-Za-z0-9]{1,60})")]
    private static partial Regex FirstOfPath();

    private sealed record Raw
    {
        public string? Contract { get; init; }
        public string? Id { get; init; }
        public string? Name { get; init; }
        public string? Description { get; init; }
        public string? Version { get; init; }
        public string? Arch { get; init; }
        public string? Run { get; init; }
        public string? Page { get; init; }
        public int? DataVersion { get; init; }
        public int? CleanupHours { get; init; }
        public string[]? Rights { get; init; } = [];
        public RawRole?[]? Roles { get; init; } = [];
        public RawDownload?[]? Downloads { get; init; } = [];
        public Dictionary<string, RawTranslation?>? Translations { get; init; }
    }

    private sealed record RawRole(string? Id, string? Name, string? Description);

    private sealed record RawTranslation(string? Name, string? Description, Dictionary<string, RawRoleText?>? Roles);

    private sealed record RawRoleText(string? Name, string? Description);

    private sealed record RawDownload(string? Name, string? Arch, string? Url, string? Sha256, long? Size);
}
