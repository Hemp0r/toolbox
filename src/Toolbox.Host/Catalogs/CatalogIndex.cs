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
public sealed record CatalogModule(string Id, string Name, string Description, IReadOnlyList<CatalogVersion> Versions)
{
    /// <returns>Die höchste, die hier läuft; null, wenn keine passt.</returns>
    public CatalogVersion? Best(ContractVersion contract, string arch)
        => Versions.FirstOrDefault(version => version.RunsOn(contract, arch));

    /// <returns>Warum es eine höhere gibt, die hier nicht läuft; sonst null.</returns>
    public string? Missed(ContractVersion contract, string arch)
    {
        var newest = Versions[0];
        return newest.Version == Best(contract, arch)?.Version ? null
            : contract.Supports(newest.Contract) ? $"{newest.Version} läuft nur auf {newest.Arch}"
            : $"{newest.Version} braucht Vertrag {newest.Contract}";
    }
}

/// <summary>
/// Der Inhalt einer toolbox.json. Anders als in module.json stört Unbekanntes nicht: Neue Felder sollen ältere Installationen
/// nicht aussperren. Ist ein Eintrag falsch, fehlt nur dieser.
/// </summary>
/// <param name="Problems">Je weggelassenem Eintrag ein Satz mit dem Grund.</param>
public sealed record CatalogIndex(string Name, IReadOnlyList<CatalogModule> Modules, IReadOnlyList<string> Problems)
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
            throw new PackageException($"Das ist kein JSON, wie es in {FileName} steht.", ex);
        }
    }

    private static CatalogIndex Read(JsonElement root)
    {
        if (Field(root, "format") is not { ValueKind: JsonValueKind.Number } format
            || !format.TryGetInt32(out var number) || number < Format)
            throw new PackageException($"In {FileName} fehlt \"format\", oder es ist ungültig.");
        if (number > Format)
            throw new PackageException("Die Liste braucht eine neuere Toolbox.");
        if (Field(root, "modules") is not { ValueKind: JsonValueKind.Array } entries)
            throw new PackageException($"In {FileName} fehlt \"modules\", oder es ist keine Liste.");
        if (entries.GetArrayLength() > MaxModules)
            throw new PackageException($"In {FileName} stehen mehr als {MaxModules} Module.");

        var modules = new List<CatalogModule>();
        var problems = new List<string>();
        foreach (var (position, entry) in entries.EnumerateArray().Index())
        {
            var id = Text(entry, "id");
            if (id is null || id.Length > 32 || !ModuleCatalog.IsValidId(id))
                problems.Add($"Eintrag {position + 1}: \"id\" ist ungültig.");
            else if (modules.Any(module => module.Id == id))
                problems.Add($"„{id}“ steht doppelt da.");
            else if (ReadModule(entry, id, problems) is { } module)
                modules.Add(module);
        }
        var name = Text(root, "name");
        return new CatalogIndex(ModuleManifest.IsText(name, 40) ? name! : "", modules, [.. problems.Take(MaxProblems)]);
    }

    private static CatalogModule? ReadModule(JsonElement entry, string id, List<string> problems)
    {
        var (name, description, list) = (Text(entry, "name"), Text(entry, "description"), Field(entry, "versions"));
        var error = !ModuleManifest.IsText(name, 40) ? "\"name\" ist ungültig"
            : !ModuleManifest.IsText(description, 200) ? "\"description\" ist ungültig"
            : list is not { ValueKind: JsonValueKind.Array } ? "\"versions\" ist keine Liste"
            : list.Value.GetArrayLength() > MaxVersions ? $"mehr als {MaxVersions} Versionen"
            : null;
        if (error is not null)
        {
            problems.Add($"„{id}“: {error}.");
            return null;
        }

        var versions = new List<CatalogVersion>();
        foreach (var (position, item) in list!.Value.EnumerateArray().Index())
        {
            var (version, wrong) = ReadVersion(item);
            if (version is null)
                problems.Add($"„{id}“, Version {position + 1} in der Liste: {wrong}.");
            else if (versions.Any(v => v.Version == version.Version && v.Arch == version.Arch))
                problems.Add($"„{id}“: Version {version.Version} steht doppelt da.");
            else
                versions.Add(version);
        }
        return versions is [] ? null : new CatalogModule(
            id, name!, description!,
            // Bei gleicher Version zuerst die für eine bestimmte Architektur.
            [.. versions.OrderByDescending(version => version.Version).ThenBy(version => version.Arch is null)]);
    }

    private static (CatalogVersion? Version, string? Error) ReadVersion(JsonElement item)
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

        static (CatalogVersion?, string) Wrong(string field) => (null, $"\"{field}\" ist ungültig");
    }

    private static JsonElement? Field(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement parent, string name)
        => Field(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
