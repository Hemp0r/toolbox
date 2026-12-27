using System.Text.Json;
using System.Text.RegularExpressions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Packages;

public sealed record ModuleRole(string Id, Text Name, Text Description);

/// <param name="Arch">"amd64" oder "arm64".</param>
/// <param name="Os">"linux", "windows" oder "macos".</param>
public sealed record ModuleDownload(string Name, string Arch, string Os, Uri Url, string Sha256, long Size);

/// <summary>Eine Route, von der über alle Module nur eine zugleich rechnet.</summary>
/// <param name="Method">In Großbuchstaben.</param>
/// <param name="Path">Ab /api/&lt;id&gt;, klein geschrieben, mit "/" vorn und ohne am Ende. "/" ist die Adresse /api/&lt;id&gt; selbst.</param>
public sealed record HeavyRoute(string Method, string Path);

/// <summary>Eine Zahl, die der Betreiber des Servers ändern kann.</summary>
public sealed record ManifestSetting(string Id, long Min, long Max, long Default);

/// <summary>Ein Weg, der ohne Anmeldung erreichbar ist, nur am Port für Share:Url.</summary>
/// <param name="Method">"GET" oder "POST".</param>
/// <param name="Path">Mit "/" vorn, 1 bis 5 Teile, jeder fest oder ganz ein Platzhalter wie "{key}".</param>
/// <param name="MaxBytes">So groß darf der Body sein. Festlegen kann ein Modul das nur für POST, sonst ist es die Vorgabe.</param>
public sealed partial record PublicRoute(string Method, string Path, int MaxBytes)
{
    internal const int DefaultMaxBytes = 4096;

    /// <summary>Der Weg ohne die Namen der Platzhalter, etwa "/s/{}". Gleiche Form heißt: derselbe Weg.</summary>
    public string Shape => Placeholder().Replace(Path, "{}");

    [GeneratedRegex(@"\{[a-z]+\}")]
    private static partial Regex Placeholder();
}

/// <summary>Der geprüfte Inhalt von module.json.</summary>
public sealed partial record ModuleManifest
{
    public const string FileName = "module.json";

    /// <summary>Hier liegen die Programme eines Pakets, nur sie sind ausführbar.</summary>
    public const string ProgramFolder = "bin";

    private const int MaxBytes = 256 * 1024;
    private const int MaxRoles = 20;
    private const int MaxEntries = 20;
    private const int MaxPublicBytes = 1_000_000;

    /// <summary>Bis hier rechnet auch JavaScript genau.</summary>
    private const long MaxNumber = (1L << 53) - 1;

    private const long MaxDownloadBytes = 200L << 20;

    /// <summary>Der Kern läuft auf Linux. Auch wer ihn zum Entwickeln auf einem Mac startet, bekommt dieselben Prüfungen.</summary>
    internal const string ServerOs = "linux";

    private static readonly string[] AllOs = [ServerOs, "windows", "macos"];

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

    /// <summary>Wo das Modul läuft, aus "linux", "windows" und "macos". Mit Prozess ist "linux" immer dabei.</summary>
    public required IReadOnlyList<string> Os { get; init; }

    /// <summary>Ergibt nur auf einem Server Sinn. Hier ohne Wirkung, der lokale Modus der App bietet es nicht an.</summary>
    public required bool ServerOnly { get; init; }

    public required IReadOnlyList<HeavyRoute> Heavy { get; init; }
    public required IReadOnlyList<ManifestSetting> Settings { get; init; }

    /// <summary>Leer ohne das Recht "public", sonst nie.</summary>
    public required IReadOnlyList<PublicRoute> Public { get; init; }

    public required IReadOnlyList<string> Rights { get; init; }
    public required IReadOnlyList<ModuleRole> Roles { get; init; }
    public required IReadOnlyList<ModuleDownload> Downloads { get; init; }

    /// <summary>Das Modul darf Verbindungen nach außen aufbauen.</summary>
    public bool Network => Rights.Contains("network");

    /// <summary>Das Modul darf Wege ohne Anmeldung anbieten, siehe <see cref="Public"/>.</summary>
    public bool IsPublic => Rights.Contains("public");

    /// <summary>Was auf diesem Server nachgeladen wird.</summary>
    public IEnumerable<ModuleDownload> OwnDownloads => Downloads
        .Where(download => download.Os == ServerOs && download.Arch == InstalledModules.Arch);

    /// <summary>
    /// Rechte, die <paramref name="before"/> noch nicht hatte. "public" auch dann, wenn nur ein Weg dazukommt oder mehr annimmt: Bestätigt hat der
    /// Admin die Wege, die er gesehen hat.
    /// </summary>
    internal IEnumerable<string> NewRights(ModuleManifest? before)
        => Rights.Where(right => before?.Rights.Contains(right) != true || right == "public" && NewPublic(before).Any());

    /// <summary>
    /// Wege ohne Anmeldung, die <paramref name="before"/> noch nicht oder nur mit einer niedrigeren Grenze hatte. Die Namen der
    /// Platzhalter zählen nicht.
    /// </summary>
    internal IEnumerable<PublicRoute> NewPublic(ModuleManifest? before)
        => Public.Where(route => before?.Public.Any(known => known.Method == route.Method && known.Shape == route.Shape
            && known.MaxBytes >= route.MaxBytes) != true);

    /// <summary>Downloads, die <paramref name="before"/> noch nicht hatte, auch solche mit neuem Inhalt.</summary>
    internal IEnumerable<ModuleDownload> NewDownloads(ModuleManifest? before) => OwnDownloads.Except(before?.Downloads ?? []);

    /// <exception cref="PackageException">Die Datei ist nicht in Ordnung oder braucht einen anderen Kern.</exception>
    public static ModuleManifest Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Length > MaxBytes)
            throw new PackageException(T($"{FileName} is larger than 256 KB."));
        try
        {
            // Zuerst: Ein neuerer Vertrag kennt Felder, die hier sonst als Fehler im Paket erschienen.
            var contract = ReadContract(json);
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
        // In den anderen Listen ist jedes Feld Pflicht oder hat eine Vorgabe, dort fällt null beim Prüfen auf.
        if (document.RootElement.TryGetProperty("public", out var routes))
            foreach (var entry in routes.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object))
                foreach (var field in entry.EnumerateObject())
                    if (field.Value.ValueKind == JsonValueKind.Null)
                        throw Invalid("public", T($"\"{field.Name}\" must not be null, leave the field out instead"));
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
        if (raw.Rights is null || raw.Rights.Any(right => right is not ("network" or "public")) || raw.Rights.Distinct().Count() < raw.Rights.Length)
            throw Invalid("rights", T($"\"network\" and \"public\" are allowed, each only once"));
        if (raw.Os is not null && (raw.Os.Length == 0 || raw.Os.Any(os => !AllOs.Contains(os)) || raw.Os.Distinct().Count() < raw.Os.Length))
            throw Invalid("os", T($"\"linux\", \"windows\" and \"macos\" are allowed, at least one and each only once"));
        if (raw.Run is not null && raw.Os?.Contains(ServerOs) == false)
            throw new PackageException(T($"This module does not run on Linux."));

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
            Os = raw.Os ?? (raw.Run is null ? AllOs : [ServerOs]),
            ServerOnly = raw.ServerOnly,
            Heavy = CheckHeavy(raw),
            Settings = CheckSettings(raw),
            Public = CheckPublic(raw),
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

    private static List<HeavyRoute> CheckHeavy(Raw raw)
    {
        var result = new List<HeavyRoute>();
        foreach (var entry in CheckList("heavy", raw.Heavy, raw))
        {
            if (entry is null || !ValidHeavy().IsMatch(entry))
                throw Invalid("heavy", T($"every entry is a method and a lower case path such as \"POST /convert\", without placeholders and without a slash at the end"));
            var parts = entry.Split(' ');
            var route = new HeavyRoute(parts[0], parts[1]);
            if (result.Contains(route))
                throw Invalid("heavy", T($"\"{entry}\" is listed twice"));
            result.Add(route);
        }
        return result;
    }

    private static List<ManifestSetting> CheckSettings(Raw raw)
    {
        var result = new List<ManifestSetting>();
        foreach (var setting in CheckList("settings", raw.Settings, raw))
        {
            if (setting?.Id is null || !ValidSetting().IsMatch(setting.Id) || setting.Type != "number")
                throw Invalid("settings", T($"every setting needs \"id\" (a-z, A-Z and 0-9, starting with a lower case letter, at most 32 characters) and \"type\", which is \"number\""));
            // Der Kern liest sie aus Umgebungsvariablen, und dort zählt Groß und Klein nicht.
            if (result.Any(known => known.Id.Equals(setting.Id, StringComparison.OrdinalIgnoreCase)))
                throw Invalid("settings", T($"\"{setting.Id}\" is listed twice"));
            if (setting is not { Min: { } min, Max: { } max, Default: { } value }
                || min < -MaxNumber || min > value || value > max || max > MaxNumber)
                throw Invalid("settings", T($"\"{setting.Id}\" needs whole numbers from {-MaxNumber} to {MaxNumber} for \"min\", \"max\" and \"default\", with \"default\" between the other two"));
            result.Add(new ManifestSetting(setting.Id, min, max, value));
        }
        return result;
    }

    private static List<PublicRoute> CheckPublic(Raw raw)
    {
        var routes = CheckList("public", raw.Public, raw);
        // Beides steht vor dem Admin: das Recht und die Wege dazu.
        if (raw.Rights!.Contains("public") ? routes.Length == 0 : raw.Public is not null)
            throw Invalid("public", T($"it lists at least one path if \"rights\" contains \"public\", and is missing otherwise"));
        var result = new List<PublicRoute>();
        foreach (var entry in routes)
        {
            if (entry?.Method is not ("GET" or "POST"))
                throw Invalid("public", T($"\"method\" is \"GET\" or \"POST\""));
            if (entry.Path is null || !ValidPublicPath().IsMatch(entry.Path) || HasSamePlaceholders(entry.Path))
                throw Invalid("public", T($"\"path\" has 1 to 5 parts such as \"/s/{"{key}"}\", each out of a-z, 0-9, \"-\" and \".\" or a placeholder out of a-z, no name twice"));
            if (entry.MaxBytes is { } bytes && (entry.Method != "POST" || bytes is < 1 or > MaxPublicBytes))
                throw Invalid("public", T($"\"maxBytes\" is between 1 and {MaxPublicBytes}, and only for \"POST\""));
            var route = new PublicRoute(entry.Method, entry.Path, entry.MaxBytes ?? PublicRoute.DefaultMaxBytes);
            if (result.Any(known => known.Method == route.Method && known.Shape == route.Shape))
                throw Invalid("public", T($"\"{route.Method} {route.Path}\" is listed twice"));
            result.Add(route);
        }
        return result;
    }

    private static bool HasSamePlaceholders(string path)
    {
        var names = path.Split('/').Where(part => part.StartsWith('{')).ToList();
        return names.Distinct().Count() < names.Count;
    }

    /// <summary>Für Felder, die nur mit einem Prozess etwas bedeuten.</summary>
    private static TItem[] CheckList<TItem>(string field, TItem[]? items, Raw raw)
    {
        if (items is not null && raw.Run is null)
            throw Invalid(field, T($"it is only allowed together with \"run\""));
        if (items?.Length > MaxEntries)
            throw Invalid(field, T($"at most {MaxEntries} entries"));
        return items ?? [];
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
            if (download.Os is null || !AllOs.Contains(download.Os))
                throw Invalid("downloads", T($"\"os\" is \"linux\", \"windows\" or \"macos\""));
            if (!Uri.TryCreate(download.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw Invalid("downloads", T($"\"url\" must start with https"));
            if (!IsHash(download.Sha256))
                throw Invalid("downloads", T($"\"sha256\" has 64 characters out of 0-9 and a-f"));
            if (download.Size is null or < 1 or > MaxDownloadBytes)
                throw Invalid("downloads", T($"\"size\" is between 1 byte and 200 MB"));
            if (result.Any(d => d.Name == download.Name && d.Arch == download.Arch && d.Os == download.Os))
                throw Invalid("downloads", T($"\"{download.Name}\" is listed twice for {download.Os} on {download.Arch}"));
            result.Add(new ModuleDownload(
                download.Name, download.Arch, download.Os, url, download.Sha256!.ToLowerInvariant(), download.Size.Value));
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

    // Weder doppelte Schrägstriche noch einer am Ende: Der Vergleich mit der Anfrage träfe sie nie, und die Route liefe ungebremst.
    [GeneratedRegex(@"^(GET|POST|PUT|PATCH|DELETE) (/|(/[a-z0-9-]+)+)\z")]
    private static partial Regex ValidHeavy();

    [GeneratedRegex(@"^[a-z][a-zA-Z0-9]{0,31}\z")]
    private static partial Regex ValidSetting();

    [GeneratedRegex(@"^(/(\{[a-z]+\}|(?!\.+(/|\z))[a-z0-9.-]+)){1,5}\z")]
    private static partial Regex ValidPublicPath();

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
        public string[]? Os { get; init; }
        public bool ServerOnly { get; init; }
        public string[]? Heavy { get; init; }
        public RawSetting?[]? Settings { get; init; }
        public RawPublicRoute?[]? Public { get; init; }
        public string[]? Rights { get; init; } = [];
        public RawRole?[]? Roles { get; init; } = [];
        public RawDownload?[]? Downloads { get; init; } = [];
        public Dictionary<string, RawTranslation?>? Translations { get; init; }
    }

    private sealed record RawRole(string? Id, string? Name, string? Description);

    private sealed record RawTranslation(string? Name, string? Description, Dictionary<string, RawRoleText?>? Roles);

    private sealed record RawRoleText(string? Name, string? Description);

    private sealed record RawDownload(string? Name, string? Arch, string? Url, string? Sha256, long? Size, string? Os = ServerOs);

    private sealed record RawSetting(string? Id, string? Type, long? Min, long? Max, long? Default);

    private sealed record RawPublicRoute(string? Method, string? Path, int? MaxBytes);
}
