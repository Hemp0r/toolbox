using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

public sealed class ModuleManifestTests
{
    private const string Example = """
        {
          "contract": "1.0",
          "id": "snippets",
          "name": "Snippets",
          "description": "Textschnipsel ablegen und auf anderen Geräten holen",
          "version": "1.0.0",
          "run": "Toolbox.Snippets.dll",
          "page": "web/index.html",
          "dataVersion": 1,
          "cleanupHours": 24,
          "rights": [],
          "roles": [],
          "downloads": []
        }
        """;

    private const string Hash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Fact]
    public void Example_from_the_design_is_read()
    {
        var manifest = Parse(Example);

        Assert.Equal(new ContractVersion(1, 0), manifest.Contract);
        Assert.Equal("snippets", manifest.Id);
        Assert.Equal("Snippets", manifest.Name.ToString());
        Assert.Equal("Textschnipsel ablegen und auf anderen Geräten holen", manifest.Description.ToString());
        Assert.Equal(new Version(1, 0, 0), manifest.Version);
        Assert.Null(manifest.Arch);
        Assert.Equal("Toolbox.Snippets.dll", manifest.Run);
        Assert.Equal("web/index.html", manifest.Page);
        Assert.Equal(1, manifest.DataVersion);
        Assert.Equal(24, manifest.CleanupHours);
        Assert.Empty(manifest.Rights);
        Assert.Empty(manifest.Roles);
        Assert.Empty(manifest.Downloads);
        Assert.False(manifest.Network);
    }

    [Fact]
    public void Optional_fields_are_read()
    {
        var manifest = Parse(With("""
            {
              "arch": "arm64",
              "rights": ["network"],
              "roles": [{"id": "editor", "name": "Bearbeiten", "description": "Darf ändern"}],
              "downloads": [
                {"name": "qpdf", "arch": "amd64", "url": "https://example.com/a.zip", "sha256": "HASH", "size": 8000000},
                {"name": "qpdf", "arch": "arm64", "url": "https://example.com/b.zip", "sha256": "HASH", "size": 209715200}
              ]
            }
            """.Replace("HASH", Hash)));

        Assert.Equal("arm64", manifest.Arch);
        Assert.True(manifest.Network);
        Assert.Equal(new ModuleRole("editor", Texts.Text.Verbatim("Bearbeiten"), Texts.Text.Verbatim("Darf ändern")), Assert.Single(manifest.Roles));
        Assert.Equal(2, manifest.Downloads.Count);
        Assert.Equal(
            new ModuleDownload("qpdf", "amd64", "linux", new Uri("https://example.com/a.zip"), Hash, 8_000_000), manifest.Downloads[0]);
    }

    [Fact]
    public void Only_the_basics_are_required()
    {
        var manifest = Parse("""
            {"contract":"1.0","id":"qr","name":"QR","description":"QR-Codes","version":"0.1.0","page":"web/index.html"}
            """);

        Assert.Null(manifest.Run);
        Assert.Empty(manifest.Rights);
    }

    [Fact]
    public void Contract_1_1_is_refused()
    {
        var error = Assert.Throws<PackageException>(() => Parse(With("""{"contract": "1.1"}""")));

        Assert.Equal("The module needs contract 1.1, this Toolbox has 1.0.", error.Explanation.In(English));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("2.0")]
    [InlineData("0.9")]
    public void Newer_contract_wins_over_unknown_fields(string contract)
    {
        var error = Assert.Throws<PackageException>(
            () => Parse(With($$$"""{"contract": "{{{contract}}}", "future": {"a": 1}}""")));

        Assert.Equal($"Das Modul braucht Vertrag {contract}, dieser Kern hat 1.0.", error.Message);
    }

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("1.2", true)]
    [InlineData("1.3", false)]
    [InlineData("2.0", false)]
    [InlineData("0.9", false)]
    public void Contract_is_supported(string needed, bool expected)
    {
        Assert.True(ContractVersion.TryParse(needed, out var version));
        Assert.Equal(expected, new ContractVersion(1, 2).Supports(version));
    }

    [Theory]
    [InlineData("contract", """{"contract": "1"}""")]
    [InlineData("contract", """{"contract": 1.0}""")]
    [InlineData("contract", """{"contract": "01.0"}""")]
    [InlineData("contract", """{"contract": null}""")]
    [InlineData("id", """{"id": "core"}""")]
    [InlineData("id", """{"id": "Snippets"}""")]
    [InlineData("id", """{"id": "1a"}""")]
    [InlineData("id", """{"id": "a-b"}""")]
    [InlineData("id", """{"id": "abcdefghijklmnopqrstuvwxyzabcdefg"}""")]
    [InlineData("id", """{"id": null}""")]
    [InlineData("name", """{"name": ""}""")]
    [InlineData("name", """{"name": "  "}""")]
    [InlineData("name", """{"name": "a\nb"}""")]
    [InlineData("name", """{"name": "12345678901234567890123456789012345678901"}""")]
    [InlineData("name", """{"name": null}""")]
    [InlineData("description", """{"description": ""}""")]
    [InlineData("version", """{"version": "1.0"}""")]
    [InlineData("version", """{"version": "1.0.0-beta"}""")]
    [InlineData("version", """{"version": "1.0.01"}""")]
    [InlineData("version", """{"version": "1.0.0.0"}""")]
    [InlineData("version", """{"version": "1.0.1000000"}""")]
    [InlineData("version", """{"version": "1.0.0\n"}""")]
    [InlineData("arch", """{"arch": "x64"}""")]
    [InlineData("run", """{"run": "../x.dll"}""")]
    [InlineData("run", """{"run": "sub/x.dll"}""")]
    [InlineData("run", """{"run": "sub\\x.dll"}""")]
    [InlineData("run", """{"run": "x.exe"}""")]
    [InlineData("run", """{"run": ".dll"}""")]
    [InlineData("run", """{"run": "--x.dll"}""")]
    [InlineData("page", """{"page": "index.html"}""")]
    [InlineData("page", """{"page": "bin/index.html"}""")]
    [InlineData("page", """{"page": "BIN/index.html"}""")]
    [InlineData("page", """{"page": "../x.html"}""")]
    [InlineData("page", """{"page": "web/../../x.html"}""")]
    [InlineData("page", """{"page": "/web/index.html"}""")]
    [InlineData("page", """{"page": "web/index.js"}""")]
    [InlineData("dataVersion", """{"dataVersion": 0}""")]
    [InlineData("cleanupHours", """{"cleanupHours": 0}""")]
    [InlineData("cleanupHours", """{"cleanupHours": 169}""")]
    [InlineData("rights", """{"rights": ["network", "network"]}""")]
    [InlineData("rights", """{"rights": null}""")]
    [InlineData("roles", """{"roles": [{"id": "a", "name": "A", "description": "A"}, {"id": "a", "name": "B", "description": "B"}]}""")]
    [InlineData("roles", """{"roles": [{"id": "a,b", "name": "A", "description": "A"}]}""")]
    [InlineData("roles", """{"roles": [null]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "../x", "arch": "amd64", "url": "https://example.com/a", "sha256": "HASH", "size": 1}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "mips", "url": "https://example.com/a", "sha256": "HASH", "size": 1}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "http://example.com/a", "sha256": "HASH", "size": 1}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "/a", "sha256": "HASH", "size": 1}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "https://example.com/a", "sha256": "abc", "size": 1}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "https://example.com/a", "sha256": "HASH", "size": 0}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "https://example.com/a", "sha256": "HASH", "size": 209715201}]}""")]
    [InlineData("downloads", """{"downloads": [{"name": "x", "arch": "amd64", "url": "https://example.com/a", "sha256": "HASH", "size": 1}, {"name": "x", "arch": "amd64", "url": "https://example.com/b", "sha256": "HASH", "size": 1}]}""")]
    [InlineData("future", """{"future": 1}""")]
    [InlineData("name", """{"name": 5}""")]
    public void Invalid_manifest_is_rejected(string field, string changes)
    {
        var error = Assert.Throws<PackageException>(() => Parse(With(changes.Replace("HASH", Hash))));

        Assert.Contains($"\"{field}\"", error.Message);
    }

    [Fact]
    public void Missing_required_fields_are_named()
    {
        foreach (var field in (string[])["contract", "id", "name", "description", "version"])
        {
            var json = JsonNode.Parse(Example)!.AsObject();
            json.Remove(field);
            Assert.Contains($"\"{field}\"", Assert.Throws<PackageException>(() => Parse(json.ToJsonString())).Message);
        }
    }

    [Fact]
    public void Module_without_process_and_page_is_rejected()
    {
        var error = Assert.Throws<PackageException>(() => Parse("""
            {"contract":"1.0","id":"qr","name":"QR","description":"QR-Codes","version":"0.1.0"}
            """));
        Assert.Contains("\"run\"", error.Message);
        Assert.Contains("\"page\"", error.Message);
    }

    [Theory]
    [InlineData("dataVersion")]
    [InlineData("cleanupHours")]
    public void Fields_of_the_process_need_a_process(string field)
    {
        var error = Assert.Throws<PackageException>(() => Parse($$"""
            {"contract":"1.0","id":"qr","name":"QR","description":"QR-Codes","version":"0.1.0","page":"web/index.html","{{field}}":1}
            """));
        Assert.Contains($"\"{field}\"", error.Message);
    }

    [Theory]
    [InlineData("dataVersion")]
    [InlineData("cleanupHours")]
    [InlineData("arch")]
    [InlineData("rights")]
    public void Null_is_refused(string field)
    {
        // Wer "dataVersion": null schreibt, meint vielleicht etwas anderes als "speichert nichts".
        var error = Assert.Throws<PackageException>(() => Parse(With($$"""{"{{field}}": null}""")));
        Assert.Contains($"\"{field}\"", error.Message);
    }

    [Fact]
    public void More_than_twenty_roles_are_rejected()
    {
        var roles = new JsonArray([.. Enumerable.Range(0, 21).Select(i =>
            (JsonNode)new JsonObject { ["id"] = $"r{i}", ["name"] = "R", ["description"] = "R" })]);
        var changes = new JsonObject { ["roles"] = roles };
        Assert.Contains("\"roles\"", Assert.Throws<PackageException>(() => Parse(With(changes.ToJsonString()))).Message);
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public void Broken_file_is_rejected(string json)
        => Assert.Contains("module.json", Assert.Throws<PackageException>(() => Parse(json)).Message);

    [Fact]
    public void Duplicate_field_is_rejected()
        => Assert.Throws<PackageException>(() => Parse(Example.Replace(
            "\"id\": \"snippets\",", "\"id\": \"snippets\", \"id\": \"other\",")));

    [Fact]
    public void Too_large_file_is_rejected()
        => Assert.Contains("256 KB", Assert.Throws<PackageException>(
            () => Parse(Example + new string(' ', 256 * 1024))).Message);

    [Fact]
    public void Example_of_contract_1_0_is_read()
    {
        // Wie im Entwurf unter „Manifest“.
        var manifest = Parse("""
            {
              "contract": "1.0",
              "id": "beispiel",
              "name": "Example",
              "description": "Shows every new field.",
              "version": "1.0.0",
              "run": "Toolbox.Beispiel.dll",
              "page": "web/index.html",
              "os": ["linux"],
              "serverOnly": true,
              "rights": ["public"],
              "heavy": ["POST /convert"],
              "settings": [
                { "id": "maxFileMegabytes", "type": "number", "min": 1, "max": 1048576, "default": 1024 }
              ],
              "public": [
                { "method": "GET", "path": "/s/{key}" },
                { "method": "POST", "path": "/hook/{key}", "maxBytes": 262144 }
              ]
            }
            """);

        Assert.Equal(["linux"], manifest.Os);
        Assert.True(manifest.ServerOnly);
        Assert.Equal((true, false), (manifest.IsPublic, manifest.Network));
        Assert.Equal([new HeavyRoute("POST", "/convert")], manifest.Heavy);
        Assert.Equal([new ManifestSetting("maxFileMegabytes", 1, 1048576, 1024)], manifest.Settings);
        Assert.Equal([new PublicRoute("GET", "/s/{key}", 4096), new PublicRoute("POST", "/hook/{key}", 262144)], manifest.Public);
    }

    [Fact]
    public void Without_the_new_fields_nothing_is_special()
    {
        var manifest = Parse(Example);
        Assert.Equal(["linux"], manifest.Os);
        Assert.Equal((false, false), (manifest.ServerOnly, manifest.IsPublic));
        Assert.Empty(manifest.Heavy);
        Assert.Empty(manifest.Settings);
        Assert.Empty(manifest.Public);
        // Eine Seite allein läuft überall.
        Assert.Equal(["linux", "windows", "macos"], ParsePage("").Os);
    }

    [Theory]
    [InlineData("""["linux"]""", true)]
    [InlineData("""["macos", "linux", "windows"]""", true)]
    [InlineData("[]", false)]
    [InlineData("""["linux", "linux"]""", false)]
    [InlineData("""["Linux"]""", false)]
    [InlineData("""["linux", "freebsd"]""", false)]
    [InlineData("""["linux", null]""", false)]
    [InlineData("\"linux\"", false)]
    [InlineData("null", false)]
    public void Os(string value, bool valid) => Check("os", value, valid);

    [Fact]
    public void Program_without_linux_does_not_run_here()
    {
        var error = Assert.Throws<PackageException>(() => Parse(With("""{"os": ["macos"]}""")));
        Assert.Equal("This module does not run on Linux.", error.Explanation.In(English));
        Assert.Equal(["macos"], ParsePage(""","os":["macos"]""").Os);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", true)]
    [InlineData("\"true\"", false)]
    [InlineData("null", false)]
    public void Server_only(string value, bool valid) => Check("serverOnly", value, valid);

    [Theory]
    [InlineData("[]", true)]
    [InlineData("""["GET /a", "POST /a", "PUT /a", "PATCH /a", "DELETE /a"]""", true)]
    [InlineData("""["POST /", "POST /pdf/merge-2"]""", true)]
    [InlineData("""["post /convert"]""", false)]
    [InlineData("""["HEAD /convert"]""", false)]
    [InlineData("""["POST convert"]""", false)]
    [InlineData("""["POST  /convert"]""", false)]
    [InlineData("""["/convert"]""", false)]
    [InlineData("""["POST /a/{id}"]""", false)]
    [InlineData("""["POST /Convert"]""", false)]
    [InlineData("""["POST /convert?x=1"]""", false)]
    [InlineData("""["POST /%63onvert"]""", false)]
    [InlineData("""["POST /convert\n"]""", false)]
    // Verglichen wird ohne Schrägstrich am Ende: Diese Einträge träfen nie, und die Route liefe ohne Sperre.
    [InlineData("""["POST /convert/"]""", false)]
    [InlineData("""["POST //convert"]""", false)]
    [InlineData("""["POST /convert", "GET /a", "POST /convert"]""", false)]
    [InlineData("""[null]""", false)]
    [InlineData("""{"POST": "/convert"}""", false)]
    public void Heavy(string value, bool valid) => Check("heavy", value, valid);

    [Theory]
    [InlineData("[]", true)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 1, "default": 1}]""", true)]
    [InlineData("""[{"id": "aB3", "type": "number", "min": -5, "max": 9007199254740991, "default": 0}]""", true)]
    [InlineData("""[{"id": "abcdefghijklmnopqrstuvwxyzABCDEF", "type": "number", "min": 1, "max": 9, "default": 9}]""", true)]
    [InlineData("""[{"id": "abcdefghijklmnopqrstuvwxyzABCDEFG", "type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "Days", "type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a:b", "type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a__b", "type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "text", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9, "default": 0}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9, "default": 10}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 9, "max": 1, "default": 5}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9007199254740992, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": -9007199254740992, "max": 9, "default": 9}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9, "default": 1.5}]""", false)]
    [InlineData("""[{"id": "a", "type": "number", "min": 1, "max": 9, "default": "5"}]""", false)]
    [InlineData("""[{"id": "days", "type": "number", "min": 1, "max": 9, "default": 9}, {"id": "daYs", "type": "number", "min": 1, "max": 9, "default": 9}]""", false)]
    [InlineData("[null]", false)]
    public void Settings(string value, bool valid) => Check("settings", value, valid);

    [Theory]
    [InlineData("-9007199254740992", "9")]
    [InlineData("1", "9007199254740992")]
    public void Settings_name_both_limits(string min, string max)
    {
        var error = Assert.Throws<PackageException>(() => Parse(With(
            $$"""{"settings": [{"id": "a", "type": "number", "min": {{min}}, "max": {{max}}, "default": 5}]}""")));
        Assert.Contains("zwischen -9007199254740991 und 9007199254740991", error.Message);
        Assert.Contains("from -9007199254740991 to 9007199254740991", error.Explanation.In(English));
    }

    [Theory]
    [InlineData("""{"method": "GET", "path": "/{name}"}""", true)]
    [InlineData("""{"method": "GET", "path": "/robots.txt"}""", true)]
    [InlineData("""{"method": "GET", "path": "/a/b-1/{c}/d/{e}"}""", true)]
    [InlineData("""{"method": "POST", "path": "/a", "maxBytes": 1}""", true)]
    [InlineData("""{"method": "POST", "path": "/a", "maxBytes": 1000000}""", true)]
    [InlineData("""{"method": "GET", "path": "/s/{key}"}, {"method": "POST", "path": "/s/{id}"}""", true)]
    [InlineData("""{"method": "GET", "path": "/s"}, {"method": "GET", "path": "/{name}"}""", true)]
    [InlineData("""{"method": "GET", "path": "/"}""", false)]
    [InlineData("""{"method": "GET", "path": ""}""", false)]
    [InlineData("""{"method": "GET", "path": "a"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a/"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a/b/c/d/e/f"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{**rest}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{id:guid}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{id?}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{id=a}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{Id}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a{id}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/{a}/{a}"}""", false)]
    [InlineData("""{"method": "GET", "path": "/.."}""", false)]
    [InlineData("""{"method": "GET", "path": "/a/."}""", false)]
    [InlineData("""{"method": "GET", "path": "/a//b"}""", false)]
    [InlineData("""{"method": "GET", "path": "/A"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a%2fb"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a\n"}""", false)]
    [InlineData("""{"method": "GET"}""", false)]
    [InlineData("""{"path": "/a"}""", false)]
    [InlineData("""{"method": "get", "path": "/a"}""", false)]
    [InlineData("""{"method": "PUT", "path": "/a"}""", false)]
    [InlineData("""{"method": "GET", "path": "/a", "maxBytes": 10}""", false)]
    [InlineData("""{"method": "POST", "path": "/a", "maxBytes": 0}""", false)]
    // Sonst gälte es wie weggelassen, also 4096.
    [InlineData("""{"method": "POST", "path": "/a", "maxBytes": null}""", false)]
    [InlineData("""{"method": "GET", "path": "/a", "maxBytes": null}""", false)]
    [InlineData("""{"method": "POST", "path": "/a", "maxBytes": 1000001}""", false)]
    [InlineData("""{"method": "GET", "path": "/s/{key}"}, {"method": "GET", "path": "/s/{id}"}""", false)]
    [InlineData("null", false)]
    [InlineData("", false)]
    public void Public_routes(string routes, bool valid)
    {
        var changes = $$"""{"rights": ["public"], "public": [{{routes}}]}""";
        if (valid)
            Assert.NotEmpty(Parse(With(changes)).Public);
        else
            Assert.Contains("\"public\"", Assert.Throws<PackageException>(() => Parse(With(changes))).Message);
    }

    [Theory]
    [InlineData("""{"rights": ["public"]}""")]
    [InlineData("""{"public": [{"method": "GET", "path": "/a"}]}""")]
    [InlineData("""{"public": []}""")]
    [InlineData("""{"rights": ["network"], "public": [{"method": "GET", "path": "/a"}]}""")]
    public void Public_routes_and_the_right_belong_together(string changes)
        => Assert.Contains("\"public\"", Assert.Throws<PackageException>(() => Parse(With(changes))).Message);

    [Theory]
    [InlineData("""["network", "public"]""", true)]
    [InlineData("""["public", "public"]""", false)]
    [InlineData("""["Public"]""", false)]
    public void Rights(string rights, bool valid)
    {
        var json = With($$"""{"rights": {{rights}}, "public": [{"method": "GET", "path": "/a"}]}""");
        if (valid)
            Assert.True(Parse(json) is { IsPublic: true, Network: true });
        else
            Assert.Contains("\"rights\"", Assert.Throws<PackageException>(() => Parse(json)).Message);
    }

    [Theory]
    [InlineData("heavy", "\"GET /a{0}\"")]
    [InlineData("settings", """{{"id": "a{0}", "type": "number", "min": 1, "max": 1, "default": 1}}""")]
    [InlineData("public", """{{"method": "GET", "path": "/a{0}"}}""")]
    public void At_most_twenty_entries(string field, string entry)
    {
        Parse(Many(20));
        Assert.Contains($"\"{field}\"", Assert.Throws<PackageException>(() => Parse(Many(21))).Message);

        string Many(int count)
        {
            var entries = string.Join(',', Enumerable.Range(0, count).Select(i => string.Format(CultureInfo.InvariantCulture, entry, i)));
            return With($$"""{"{{field}}": [{{entries}}], "rights": [{{(field == "public" ? "\"public\"" : "")}}]}""");
        }
    }

    [Theory]
    [InlineData("heavy", """["GET /a"]""")]
    [InlineData("settings", """[{"id": "a", "type": "number", "min": 1, "max": 1, "default": 1}]""")]
    [InlineData("public", """[{"method": "GET", "path": "/a"}],"rights":["public"]""")]
    public void New_fields_of_the_process_need_a_process(string field, string value)
        => Assert.Contains($"\"{field}\"", Assert.Throws<PackageException>(() => ParsePage($",\"{field}\":{value}")).Message);

    [Theory]
    [InlineData("settings", """{"id": "a", "type": "number", "min": 1, "max": 9, "default": 5}""")]
    [InlineData("downloads", """{"name": "a", "arch": "amd64", "os": "linux", "url": "https://example.com/a", "sha256": "HASH", "size": 1}""")]
    public void Null_is_refused_in_every_field_of_an_entry(string field, string json)
    {
        var entry = JsonNode.Parse(json.Replace("HASH", Hash))!.AsObject();
        Parse(Changed(entry));
        foreach (var name in entry.Select(p => p.Key).ToList())
        {
            var changed = entry.DeepClone().AsObject();
            changed[name] = null;
            Assert.Contains($"\"{field}\"", Assert.Throws<PackageException>(() => Parse(Changed(changed))).Message);
        }

        string Changed(JsonObject value) => With($$"""{"{{field}}": [{{value.ToJsonString()}}]}""");
    }

    [Fact]
    public void Only_downloads_for_linux_count_here()
    {
        const string Download = """{"name": "NAME", "arch": "ARCH", "os": "OS", "url": "https://example.com/a", "sha256": "HASH", "size": 1}""";
        string[] all =
        [
            For("a", "amd64", "linux"), For("a", "arm64", "linux"), For("a", "amd64", "windows"), For("b", "arm64", "macos"),
            For("b", "amd64", "macos"),
        ];
        var manifest = Parse(With($$"""{"downloads": [{{string.Join(',', all)}}]}"""));

        Assert.Equal(5, manifest.Downloads.Count);
        Assert.Equal([("a", "linux")], manifest.OwnDownloads.Select(download => (download.Name, download.Os)));
        // "b" gibt es für Linux gar nicht, also fehlt es hier auch nicht.
        Assert.Null(PackageDownloads.FindMissing(manifest.Downloads, "amd64"));

        foreach (var wrong in (string[])[$"{For("a", "amd64", "linux")},{Download.Replace("\"os\": \"OS\", ", "")
            .Replace("NAME", "a").Replace("ARCH", "amd64").Replace("HASH", Hash)}", For("a", "amd64", "Linux"), For("a", "amd64", "")])
            Assert.Contains("\"downloads\"", Assert.Throws<PackageException>(() => Parse(With($$"""{"downloads": [{{wrong}}]}"""))).Message);

        static string For(string name, string arch, string os)
            => Download.Replace("NAME", name).Replace("ARCH", arch).Replace("\"OS\"", $"\"{os}\"").Replace("HASH", Hash);
    }

    private static void Check(string field, string value, bool valid)
    {
        var json = With($$"""{"{{field}}": {{value}}}""");
        if (valid)
            Parse(json);
        else
            Assert.Contains($"\"{field}\"", Assert.Throws<PackageException>(() => Parse(json)).Message);
    }

    /// <summary>Ein Modul nur mit Seite.</summary>
    private static ModuleManifest ParsePage(string more)
        => Parse($$"""{"contract":"1.0","id":"qr","name":"QR","description":"QR-Codes","version":"0.1.0","page":"web/index.html"{{more}}}""");

    /// <summary>Das Beispiel mit geänderten oder zusätzlichen Feldern.</summary>
    private static string With(string changes)
    {
        var json = JsonNode.Parse(Example)!.AsObject();
        foreach (var (name, value) in JsonNode.Parse(changes)!.AsObject())
            json[name] = value?.DeepClone();
        return json.ToJsonString();
    }

    private static ModuleManifest Parse(string json) => ModuleManifest.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Translations_work_with_contract_1_0()
    {
        var manifest = Parse("""
            {
              "contract": "1.0", "id": "qr", "name": "QR codes", "description": "Creates QR codes", "version": "0.1.0", "page": "web/index.html",
              "roles": [{"id": "admin", "name": "Admin", "description": "May change everything"}, {"id": "guest", "name": "Guest", "description": "May look"}],
              "translations": {
                "de": {"description": "Erstellt QR-Codes", "roles": {"admin": {"description": "Darf alles ändern"}}},
                "fr": {"name": "Codes QR"}
              }
            }
            """);

        Assert.Equal("QR codes", manifest.Name.In(German));
        Assert.Equal("Erstellt QR-Codes", manifest.Description.In(German));
        Assert.Equal("Creates QR codes", manifest.Description.In(English));
        Assert.Equal(("Admin", "Darf alles ändern"), (manifest.Roles[0].Name.In(German), manifest.Roles[0].Description.In(German)));
        Assert.Equal("May change everything", manifest.Roles[0].Description.In(English));
        Assert.Equal("May look", manifest.Roles[1].Description.In(German));
    }

    [Theory]
    [InlineData("""{"de": {"name": ""}}""", "1 bis 40")]
    [InlineData("""{"de": null}""", "1 bis 40")]
    [InlineData("""{"de": {"title": "QR"}}""", "Feld \"title\"")]
    [InlineData("""{"de": {"roles": {"admin": {"name": "Admin"}}}}""", "keine Rolle \"admin\"")]
    [InlineData("null", "null")]
    [InlineData("[]", "translations")]
    public void Wrong_translations_are_refused(string translations, string error)
    {
        var refused = Assert.Throws<PackageException>(() => Parse($$"""
            {"contract":"1.0","id":"qr","name":"QR","description":"QR-Codes","version":"0.1.0","page":"web/index.html","translations":{{translations}}}
            """));

        Assert.Contains(error, refused.Message);
    }

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-AT");
}
