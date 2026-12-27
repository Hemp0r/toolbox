using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Was in einer toolbox.json stehen darf und welche Version daraus hier läuft.</summary>
public sealed class CatalogIndexTests
{
    private const string Hash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static readonly ContractVersion Contract = new(1, 0);

    [Fact]
    public void Example_from_the_design_is_read()
    {
        var index = CatalogIndex.Parse(Encoding.UTF8.GetBytes($$"""
            {
              "format": 1,
              "name": "Bertas Module",
              "modules": [
                {
                  "id": "wetter",
                  "name": "Wetter",
                  "description": "Wetter für deinen Ort",
                  "versions": [
                    {
                      "version": "1.4.0",
                      "contract": "1.0",
                      "url": "https://example.com/wetter-1.4.0.zip",
                      "sha256": "{{Hash.ToUpperInvariant()}}",
                      "size": 1843200
                    }
                  ]
                }
              ]
            }
            """));

        Assert.Equal("Bertas Module", index.Name);
        Assert.Empty(index.Problems);
        var module = Assert.Single(index.Modules);
        Assert.Equal(("wetter", "Wetter", "Wetter für deinen Ort"), (module.Id, module.Name.ToString(), module.Description.ToString()));
        Assert.Equal(
            new CatalogVersion(new Version(1, 4, 0), Contract, null, new Uri("https://example.com/wetter-1.4.0.zip"), Hash, 1843200),
            Assert.Single(module.Versions));
        Assert.Null(module.Missed(Contract, "amd64")?.ToString());
    }

    [Theory]
    [InlineData("<!doctype html><title>Anmelden</title>", "kein JSON")]
    [InlineData("""{"format":1,"modules":[""", "kein JSON")]
    [InlineData("[]", "\"format\"")]
    [InlineData("null", "\"format\"")]
    [InlineData("""{"modules":[]}""", "\"format\"")]
    [InlineData("""{"format":"1","modules":[]}""", "\"format\"")]
    [InlineData("""{"format":0,"modules":[]}""", "\"format\"")]
    [InlineData("""{"format":2,"modules":"anders"}""", "braucht eine neuere Toolbox")]
    [InlineData("""{"format":1}""", "\"modules\"")]
    [InlineData("""{"format":1,"modules":{}}""", "\"modules\"")]
    public void Unusable_file_is_refused(string json, string reason)
        => Assert.Contains(reason, Assert.Throws<PackageException>(() => CatalogIndex.Parse(Encoding.UTF8.GetBytes(json))).Message);

    [Fact]
    public void More_than_200_modules_are_refused()
    {
        Assert.Equal(200, Parse([.. Enumerable.Range(0, 200).Select(i => Module($"m{i}"))]).Modules.Count);
        var error = Assert.Throws<PackageException>(() => Parse([.. Enumerable.Range(0, 201).Select(i => Module($"m{i}"))]));
        Assert.Contains("200", error.Message);
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        var version = Version("1.0.0");
        version["neu"] = 1;
        var module = Module("wetter", version);
        module["neu"] = new JsonObject { ["a"] = 1 };
        var index = CatalogIndex.Parse(Encoding.UTF8.GetBytes(
            new JsonObject { ["format"] = 1, ["neu"] = true, ["modules"] = new JsonArray(module) }.ToJsonString()));

        Assert.Empty(index.Problems);
        Assert.Single(Assert.Single(index.Modules).Versions);
        Assert.Equal("", index.Name);
    }

    [Theory]
    [InlineData("id", null)]
    [InlineData("id", 7)]
    [InlineData("id", "Groß")]
    [InlineData("id", "a-b")]
    [InlineData("id", "../a")]
    [InlineData("id", "abcdefghijklmnopqrstuvwxyzabcdefg")]
    [InlineData("name", null)]
    [InlineData("name", "")]
    [InlineData("name", "a\nb")]
    [InlineData("name", "12345678901234567890123456789012345678901")]
    [InlineData("description", null)]
    [InlineData("description", " ")]
    [InlineData("versions", null)]
    [InlineData("versions", "1.0.0")]
    public void One_bad_entry_does_not_hide_the_others(string field, object? value)
    {
        var bad = Module("schlecht");
        bad[field] = JsonValue.Create(value);
        var index = Parse(Module("vorher"), bad, Module("nachher"));

        Assert.Equal(["vorher", "nachher"], index.Modules.Select(module => module.Id));
        var problem = Assert.Single(index.Problems);
        Assert.Contains($"\"{field}\"", problem.ToString());
        // Eine ungültige ID steht nicht in der Meldung, sie könnte alles enthalten.
        Assert.Contains(field == "id" ? "Eintrag 2" : "schlecht", problem.ToString());
    }

    [Theory]
    [InlineData("tokens")]
    [InlineData("modules")]
    public void Reserved_ids_are_refused(string id)
    {
        var index = Parse(Module(id));
        Assert.Empty(index.Modules);
        Assert.Single(index.Problems);
    }

    [Fact]
    public void Entries_that_are_no_objects_are_dropped()
    {
        var index = CatalogIndex.Parse("""{"format":1,"modules":[1,null,"a",[]]}"""u8.ToArray());
        Assert.Empty(index.Modules);
        Assert.Equal(4, index.Problems.Count);
    }

    [Fact]
    public void Second_module_with_the_same_id_is_dropped()
    {
        var index = Parse(Module("wetter", Version("1.0.0")), Module("wetter", Version("9.0.0")));
        Assert.Equal(new Version(1, 0, 0), Assert.Single(index.Modules).Best(Contract, "amd64")!.Version);
        Assert.Contains("doppelt", Assert.Single(index.Problems).ToString());
    }

    [Fact]
    public void Module_with_more_than_20_versions_is_dropped()
    {
        Assert.Single(Parse(Module("wetter", [.. Enumerable.Range(0, 20).Select(i => Version($"1.{i}.0"))])).Modules);
        var index = Parse(Module("wetter", [.. Enumerable.Range(0, 21).Select(i => Version($"1.{i}.0"))]));
        Assert.Empty(index.Modules);
        Assert.Contains("20", Assert.Single(index.Problems).ToString());
    }

    [Theory]
    [InlineData("version", null)]
    [InlineData("version", "1.0")]
    [InlineData("version", "1.0.0-beta")]
    [InlineData("contract", null)]
    [InlineData("contract", "1")]
    [InlineData("arch", "x64")]
    [InlineData("arch", 1)]
    [InlineData("url", null)]
    [InlineData("url", "http://example.com/a.zip")]
    [InlineData("url", "file:///etc/passwd")]
    [InlineData("url", "/a.zip")]
    [InlineData("sha256", null)]
    [InlineData("sha256", "abc")]
    [InlineData("size", null)]
    [InlineData("size", 0)]
    [InlineData("size", 209715201)]
    [InlineData("size", 1.5)]
    [InlineData("size", "10")]
    public void Bad_version_is_dropped(string field, object? value)
    {
        var bad = Version("2.0.0");
        bad[field] = JsonValue.Create(value);
        var index = Parse(Module("wetter", bad, Version("1.0.0")));

        Assert.Equal(new Version(1, 0, 0), Assert.Single(Assert.Single(index.Modules).Versions).Version);
        Assert.Contains($"\"{field}\"", Assert.Single(index.Problems).ToString());

        // Bleibt keine Version übrig, fehlt das ganze Modul.
        Assert.Empty(Parse(Module("wetter", (JsonObject)bad.DeepClone())).Modules);
    }

    [Fact]
    public void Same_version_twice_is_dropped_except_for_another_architecture()
    {
        var index = Parse(Module("wetter",
            Version("1.0.0", arch: "amd64", size: 1), Version("1.0.0", arch: "arm64", size: 2), Version("1.0.0", size: 3),
            Version("1.0.0", arch: "arm64", size: 4)));

        var module = Assert.Single(index.Modules);
        Assert.Equal([1, 2, 3], module.Versions.Select(version => version.Size).Order());
        Assert.Contains("doppelt", Assert.Single(index.Problems).ToString());
        // Die eigene Architektur geht vor.
        Assert.Equal(1, module.Best(Contract, "amd64")!.Size);
        Assert.Equal(2, module.Best(Contract, "arm64")!.Size);
    }

    [Fact]
    public void Newest_version_that_fits_wins()
    {
        var module = Assert.Single(Parse(Module("wetter",
            Version("1.9.0"), Version("1.11.0", contract: "1.2"), Version("1.10.0"), Version("1.2.0"))).Modules);

        Assert.Equal(new Version(1, 10, 0), module.Best(Contract, "amd64")!.Version);
        Assert.Equal("1.11.0 braucht Vertrag 1.2", module.Missed(Contract, "amd64")?.ToString());
        Assert.Equal(new Version(1, 11, 0), module.Best(new ContractVersion(1, 2), "amd64")!.Version);
        Assert.Null(module.Missed(new ContractVersion(1, 2), "amd64"));
    }

    [Fact]
    public void Other_architecture_is_skipped()
    {
        var module = Assert.Single(Parse(Module("wetter", Version("1.0.0", arch: "arm64"))).Modules);
        Assert.Null(module.Best(Contract, "amd64"));
        Assert.Equal("1.0.0 läuft nur auf arm64", module.Missed(Contract, "amd64")?.ToString());
        Assert.NotNull(module.Best(Contract, "arm64"));
    }

    [Fact]
    public void Number_of_problems_is_limited()
        => Assert.Equal(20, CatalogIndex.Parse(Encoding.UTF8.GetBytes(
            $$"""{"format":1,"modules":[{{string.Join(',', Enumerable.Repeat("1", 200))}}]}""")).Problems.Count);

    private static CatalogIndex Parse(params JsonObject[] modules)
        => CatalogIndex.Parse(Encoding.UTF8.GetBytes(
            new JsonObject { ["format"] = 1, ["name"] = "Test", ["modules"] = new JsonArray([.. modules]) }.ToJsonString()));

    private static JsonObject Module(string id, params JsonObject[] versions) => new()
    {
        ["id"] = id,
        ["name"] = "Name",
        ["description"] = "Beschreibung",
        ["versions"] = new JsonArray(versions is [] ? [Version("1.0.0")] : [.. versions]),
    };

    private static JsonObject Version(string version, string contract = "1.0", string? arch = null, long size = 10)
    {
        var json = new JsonObject
        {
            ["version"] = version, ["contract"] = contract, ["url"] = "https://example.com/a.zip", ["sha256"] = Hash, ["size"] = size,
        };
        if (arch is not null)
            json["arch"] = arch;
        return json;
    }

    [Fact]
    public void Catalog_shows_the_translated_description()
    {
        var good = Module("a");
        good["translations"] = JsonNode.Parse("""{"de": {"description": "Auf Deutsch"}, "fr": 1}""");
        var bad = Module("b");
        bad["translations"] = JsonNode.Parse("""{"de": {"name": 1, "description": "Auf Deutsch"}}""");
        var strange = Module("c");
        strange["translations"] = "de";

        var index = Parse(good, bad, strange);

        Assert.Equal(["Auf Deutsch", "Auf Deutsch", "Beschreibung"], index.Modules.Select(m => m.Description.In(CultureInfo.GetCultureInfo("de"))));
        Assert.All(index.Modules, m => Assert.Equal(("Name", "Beschreibung"),
            (m.Name.ToString(), m.Description.In(CultureInfo.GetCultureInfo("en")))));
        Assert.Equal("„b“: die Übersetzung von \"name\" ist ungültig.", Assert.Single(index.Problems).ToString());
    }
}
