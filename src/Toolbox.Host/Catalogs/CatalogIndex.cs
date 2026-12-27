using System.Text.Json;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="Arch">null: läuft überall.</param>
public sealed record CatalogVersion(Version Version, ContractVersion Contract, string? Arch, Uri Url, string Sha256, long Size)
{
    internal bool RunsOn(ContractVersion contract, string arch) => contract.Supports(Contract) && (Arch is null || Arch == arch);
}

/// <param name="Versions">Absteigend.</param>
public sealed record CatalogModule(string Id, Text Name, Text Description, IReadOnlyList<CatalogVersion> Versions)
{
    /// <returns>Die höchste, die hier läuft; null, wenn keine passt.</returns>
    public CatalogVersion? Best(ContractVersion contract, string arch)
        => Versions.FirstOrDefault(version => version.RunsOn(contract, arch));

    /// <returns>Warum es eine höhere gibt, die hier nicht läuft; sonst null.</returns>
    public Text? Missed(ContractVersion contract, string arch)
    {
        var newest = Versions[0];
        return newest.Version == Best(contract, arch)?.Version ? null
            : contract.Supports(newest.Contract) ? T($"{newest.Version} only runs on {newest.Arch}")
            : T($"{newest.Version} needs contract {newest.Contract}");
    }
}

/// <summary>
/// Der Inhalt einer toolbox.json. Anders als in module.json stört Unbekanntes nicht: Neue Felder sollen ältere Installationen
/// nicht aussperren. Ist ein Eintrag falsch, fehlt nur dieser.
/// </summary>
/// <param name="Problems">Je weggelassenem Eintrag ein Satz mit dem Grund.</param>
public sealed record CatalogIndex(string Name, IReadOnlyList<CatalogModule> Modules, IReadOnlyList<Text> Problems)
{
    public const string FileName = "toolbox.json";
    public const int MaxBytes = 1 << 20;

    private const int Format = 1;
    private const int MaxModules = 200;
    private const int MaxVersions = 20;
    private const int MaxProblems = 20;

    /// <exception cref="PackageException">Die Datei als Ganzes ist nicht brauchbar.</exception>
    public static CatalogIndex Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new() { AllowDuplicateProperties = false });
            return Read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: Text mit einem halben Zeichen wie "\ud800".
            throw new PackageException(T($"This is not JSON as expected in {FileName}."), ex);
        }
    }

    private static CatalogIndex Read(JsonElement root)
    {
        if (Field(root, "format") is not { ValueKind: JsonValueKind.Number } format
            || !format.TryGetInt32(out var number) || number < Format)
            throw new PackageException(T($"In {FileName}, \"format\" is missing or invalid."));
        if (number > Format)
            throw new PackageException(T($"The list needs a newer Toolbox."));
        if (Field(root, "modules") is not { ValueKind: JsonValueKind.Array } entries)
            throw new PackageException(T($"In {FileName}, \"modules\" is missing or not a list."));
        if (entries.GetArrayLength() > MaxModules)
            throw new PackageException(T($"{FileName} contains more than {MaxModules} modules."));

        var modules = new List<CatalogModule>();
        var problems = new List<Text>();
        foreach (var (position, entry) in entries.EnumerateArray().Index())
        {
            var id = Text(entry, "id");
            if (id is null || id.Length > 32 || !ModuleCatalog.IsValidId(id))
                problems.Add(T($"Entry {position + 1}: \"id\" is invalid."));
            else if (modules.Any(module => module.Id == id))
                problems.Add(T($"“{id}” is listed twice."));
            else if (ReadModule(entry, id, problems) is { } module)
                modules.Add(module);
        }
        var name = Text(root, "name");
        return new CatalogIndex(ModuleManifest.IsText(name, 40) ? name! : "", modules, [.. problems.Take(MaxProblems)]);
    }

    private static CatalogModule? ReadModule(JsonElement entry, string id, List<Text> problems)
    {
        var (name, description, list) = (Text(entry, "name"), Text(entry, "description"), Field(entry, "versions"));
        var error = !ModuleManifest.IsText(name, 40) ? T($"\"name\" is invalid")
            : !ModuleManifest.IsText(description, 200) ? T($"\"description\" is invalid")
            : list is not { ValueKind: JsonValueKind.Array } ? T($"\"versions\" is not a list")
            : list.Value.GetArrayLength() > MaxVersions ? T($"more than {MaxVersions} versions")
            : null;
        if (error is not null)
        {
            problems.Add(T($"“{id}”: {error}."));
            return null;
        }

        var versions = new List<CatalogVersion>();
        foreach (var (position, item) in list!.Value.EnumerateArray().Index())
        {
            var (version, wrong) = ReadVersion(item);
            if (version is null)
                problems.Add(T($"“{id}”, version {position + 1} in the list: {wrong}."));
            else if (versions.Any(v => v.Version == version.Version && v.Arch == version.Arch))
                problems.Add(T($"“{id}”: version {version.Version} is listed twice."));
            else
                versions.Add(version);
        }
        return versions is [] ? null : new CatalogModule(
            id, Translate("name", name!, 40), Translate("description", description!, 200),
            // Bei gleicher Version zuerst die für eine bestimmte Architektur.
            [.. versions.OrderByDescending(version => version.Version).ThenBy(version => version.Arch is null)]);

        // Taugt eine Übersetzung nichts, gilt das Original. Darauf hinweisen genügt.
        Text Translate(string field, string original, int max)
        {
            var german = Field(entry, "translations") is { } all && Field(all, "de") is { } de ? Field(de, field) : null;
            if (german is null)
                return Texts.Text.Verbatim(original);
            if (german is { ValueKind: JsonValueKind.String } value && ModuleManifest.IsText(value.GetString(), max))
                return Texts.Text.Translated(original, new Dictionary<string, string> { ["de"] = value.GetString()! });
            problems.Add(T($"“{id}”: the translation of \"{field}\" is invalid."));
            return Texts.Text.Verbatim(original);
        }
    }

    private static (CatalogVersion? Version, Text? Error) ReadVersion(JsonElement item)
    {
        var version = Text(item, "version");
        if (!ModuleManifest.IsVersion(version))
            return Wrong("version");
        if (!ContractVersion.TryParse(Text(item, "contract"), out var contract))
            return Wrong("contract");
        var arch = Text(item, "arch");
        if (Field(item, "arch") is not null && (arch is null || !ModuleManifest.IsArch(arch)))
            return Wrong("arch");
        if (!Uri.TryCreate(Text(item, "url"), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            return Wrong("url");
        var hash = Text(item, "sha256");
        if (!ModuleManifest.IsHash(hash))
            return Wrong("sha256");
        if (Field(item, "size") is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt64(out var size)
            || size is < 1 or > PackageUploads.MaxBytes)
            return Wrong("size");
        return (new CatalogVersion(Version.Parse(version!), contract, arch, url, hash!.ToLowerInvariant(), size), null);

        static (CatalogVersion?, Text) Wrong(string field) => (null, T($"\"{field}\" is invalid"));
    }

    private static JsonElement? Field(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement parent, string name)
        => Field(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
