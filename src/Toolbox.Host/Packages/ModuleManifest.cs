using System.Text.Json;
using System.Text.RegularExpressions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Packages;

public sealed record ModuleRole(string Id, string Name, string Description);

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
    public required string Name { get; init; }
    public required string Description { get; init; }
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

    /// <exception cref="PackageException">Die Datei ist nicht in Ordnung oder braucht einen anderen Kern.</exception>
    public static ModuleManifest Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Length > MaxBytes)
            throw new PackageException($"{FileName} ist größer als 256 KB.");
        try
        {
            // Zuerst: Ein neuerer Vertrag kennt Felder, die hier sonst als Fehler im Paket erschienen.
            var contract = ReadContract(json);
            if (!ContractVersion.Current.Supports(contract))
                throw new PackageException(
                    $"Das Modul braucht Vertrag {contract}, dieser Kern hat {ContractVersion.Current}.");
            var raw = JsonSerializer.Deserialize<Raw>(json.Span, Json)!;
            RefuseNull(json);
            return Check(raw, contract);
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{FileName} ist ungültig{FieldOf(ex)}.", ex);
        }
        catch (InvalidOperationException ex)
        {
            // Text mit einem halben Zeichen wie "\ud800".
            throw new PackageException($"{FileName} ist ungültig.", ex);
        }
    }

    private static ContractVersion ReadContract(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new PackageException($"{FileName} muss ein JSON-Objekt sein.");
        return document.RootElement.TryGetProperty("contract", out var value)
            && value.ValueKind == JsonValueKind.String
            && ContractVersion.TryParse(value.GetString(), out var contract)
                ? contract
                : throw Invalid("contract", "erwartet wird eine Version wie \"1.0\"");
    }

    /// <summary>Im eingelesenen Objekt sähe null aus wie ein fehlendes Feld, und das hat eine Bedeutung.</summary>
    private static void RefuseNull(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var field in document.RootElement.EnumerateObject())
            if (field.Value.ValueKind == JsonValueKind.Null)
                throw Invalid(field.Name, "null ist nicht erlaubt, dann fehlt das Feld ganz");
    }

    private static ModuleManifest Check(Raw raw, ContractVersion contract)
    {
        if (raw.Id is null || raw.Id.Length > 32 || !ModuleCatalog.IsValidId(raw.Id))
            throw Invalid("id", "erlaubt sind a-z und 0-9, beginnend mit einem Buchstaben, höchstens 32 Zeichen, "
                + "und keine ID des Kerns");
        if (!IsText(raw.Name, 40))
            throw Invalid("name", "erwartet werden 1 bis 40 Zeichen");
        if (!IsText(raw.Description, 200))
            throw Invalid("description", "erwartet werden 1 bis 200 Zeichen");
        if (raw.Version is null || !ValidVersion().IsMatch(raw.Version))
            throw Invalid("version", "erwartet werden drei Zahlen wie \"1.4.0\"");
        if (raw.Arch is not null && !IsArch(raw.Arch))
            throw Invalid("arch", "erlaubt sind \"amd64\" und \"arm64\"");
        if (raw.Run is not null && !ValidRun().IsMatch(raw.Run))
            throw Invalid("run", "erwartet wird der Name einer DLL im Wurzelverzeichnis des Pakets");
        if (raw.Page is not null && !IsPage(raw.Page))
            throw Invalid("page", "erwartet wird eine .html-Datei in einem Unterordner, nicht in \"bin\"");
        if (raw.Run is null && raw.Page is null)
            throw new PackageException($"In {FileName} fehlen \"run\" und \"page\". Eines davon braucht jedes Modul.");
        if (raw.DataVersion is { } data && (data < 1 || raw.Run is null))
            throw Invalid("dataVersion", "erwartet wird eine ganze Zahl ab 1, und nur zusammen mit \"run\"");
        if (raw.CleanupHours is { } hours && (hours is < 1 or > 168 || raw.Run is null))
            throw Invalid("cleanupHours", "erwartet werden 1 bis 168 Stunden, und nur zusammen mit \"run\"");
        if (raw.Rights is null || raw.Rights.Any(right => right != "network") || raw.Rights.Length > 1)
            throw Invalid("rights", "erlaubt ist nur \"network\", und nur einmal");

        return new ModuleManifest
        {
            Contract = contract,
            Id = raw.Id,
            Name = raw.Name!,
            Description = raw.Description!,
            Version = Version.Parse(raw.Version),
            Arch = raw.Arch,
            Run = raw.Run,
            Page = raw.Page,
            DataVersion = raw.DataVersion,
            CleanupHours = raw.CleanupHours,
            Rights = raw.Rights,
            Roles = CheckRoles(raw.Roles),
            Downloads = CheckDownloads(raw.Downloads),
        };
    }

    private static List<ModuleRole> CheckRoles(RawRole?[]? roles)
    {
        if (roles is null || roles.Length > MaxRoles)
            throw Invalid("roles", $"höchstens {MaxRoles} Rollen");
        var result = new List<ModuleRole>();
        foreach (var role in roles)
        {
            if (role?.Id is null || role.Id.Length > 32 || !ValidRole().IsMatch(role.Id)
                || !IsText(role.Name, 40) || !IsText(role.Description, 200))
                throw Invalid("roles", "jede Rolle braucht \"id\" (a-z und 0-9, höchstens 32 Zeichen), \"name\" und \"description\"");
            if (result.Any(r => r.Id == role.Id))
                throw Invalid("roles", $"die Rolle \"{role.Id}\" ist doppelt");
            result.Add(new ModuleRole(role.Id, role.Name!, role.Description!));
        }
        return result;
    }

    private static List<ModuleDownload> CheckDownloads(RawDownload?[]? downloads)
    {
        if (downloads is null)
            throw Invalid("downloads", "erwartet wird eine Liste");
        var result = new List<ModuleDownload>();
        foreach (var download in downloads)
        {
            if (download?.Name is null || !ValidDownload().IsMatch(download.Name))
                throw Invalid("downloads", "\"name\" darf nur a-z, 0-9 und \"-\" enthalten, höchstens 32 Zeichen");
            if (download.Arch is null || !IsArch(download.Arch))
                throw Invalid("downloads", "\"arch\" ist \"amd64\" oder \"arm64\"");
            if (!Uri.TryCreate(download.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw Invalid("downloads", "\"url\" muss mit https beginnen");
            if (!IsHash(download.Sha256))
                throw Invalid("downloads", "\"sha256\" hat 64 Zeichen aus 0-9 und a-f");
            if (download.Size is null or < 1 or > MaxDownloadBytes)
                throw Invalid("downloads", "\"size\" liegt zwischen 1 Byte und 200 MB");
            if (result.Any(d => d.Name == download.Name && d.Arch == download.Arch))
                throw Invalid("downloads", $"\"{download.Name}\" ist für {download.Arch} doppelt");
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

    private static PackageException Invalid(string field, string expected)
        => new($"In {FileName} ist \"{field}\" ungültig: {expected}.");

    /// <summary>Der Name des Feldes aus der Fehlermeldung, ohne ihren übrigen englischen Text.</summary>
    private static string FieldOf(JsonException ex)
    {
        if (UnknownField().Match(ex.Message) is { Success: true } unknown)
            return $": Das Feld \"{unknown.Groups[1].Value}\" ist unbekannt";
        if (DuplicateField().Match(ex.Message) is { Success: true } duplicate)
            return $": Das Feld \"{duplicate.Groups[1].Value}\" ist doppelt";
        return FirstOfPath().Match(ex.Path ?? "") is { Success: true } path
            ? $": Das Feld \"{path.Groups[1].Value}\" hat den falschen Typ"
            : ex.LineNumber is { } line ? $", Zeile {line + 1}" : "";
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
    }

    private sealed record RawRole(string? Id, string? Name, string? Description);

    private sealed record RawDownload(string? Name, string? Arch, string? Url, string? Sha256, long? Size);
}
