using System.Globalization;
using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Toolbox.Client;
using Toolbox.Web.Components;

namespace Toolbox.Web.Tests;

/// <summary>Was ein Paket will, und der Weg dahin über das Hochladen.</summary>
public sealed class InstallDialogTests : WebTest
{
    private static readonly KnownUser Anna = new(Guid.Parse("0190a000-0000-7000-8000-00000000a001"), "anna", false);

    private static readonly PackagePreview Package = new(
        "dokumente", "Dokumente", "Schwärzt PDFs.", "1.4.0", PackageSource.Upload, "inhalt", null,
        ["network"], [new("qpdf", "github.com", 8_000_000)], [new("bearbeiten", "Bearbeiten", "Darf ändern.")],
        ["network"], [new("qpdf", "github.com", 8_000_000)], null);

    private static readonly PackagePreview Foreign = Package with
    {
        Source = PackageSource.Community, Address = "https://example.com/berta/wetter",
    };

    private int _started;
    private int _cancelled;

    public InstallDialogTests()
        => Api.Overview = Api.Overview with { Users = [Anna], Groups = ["familie"], AllowUpload = true };

    private IRenderedComponent<InstallDialog> Open(PackagePreview package) => Render<InstallDialog>(p => p
        .Add(d => d.Package, package).Add(d => d.Overview, Api.Overview)
        .Add(d => d.OnStarted, () => _started++).Add(d => d.OnCancel, () => _cancelled++));

    private IRenderedComponent<PackageUpload> OpenUpload() => Render<PackageUpload>(p => p
        .Add(u => u.Overview, Api.Overview).Add(u => u.OnStarted, () => _started++));

    private static string Flat(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static readonly PublicWay[] Ways = [new("GET", "/s/{key}", 4096), new("POST", "/hook/{key}", 262_144)];

    private static IEnumerable<string> RightsIn(IRenderedComponent<InstallDialog> dialog)
        => dialog.Find("dd").Children.Select(line => line.TextContent);

    private static void Speak(string language)
        => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Fact]
    public void Shows_what_a_package_wants_before_installing()
    {
        var dialog = Open(Package);

        var text = Flat(dialog.Find(".paket").TextContent);
        Assert.Contains("Dokumente 1.4.0 installieren?", text);
        Assert.Contains("Schwärzt PDFs.", text);
        Assert.Contains("Rechte Verbindungen ins Netz", text);
        Assert.Contains("Lädt nach qpdf von github.com, 8 MB", text);
        Assert.Contains("Rollen Bearbeiten", text);
        Assert.Contains("Installiere nur, wem du vertraust.", text);
        Assert.DoesNotContain("nicht abschotten", text);
        Assert.Empty(Writes);

        Button(dialog, "Installieren").Click();

        dialog.WaitForAssertion(() => Assert.Equal(1, _started));
        Assert.Equal(
            ["""POST /api/modules/dokumente/install {"content":"inhalt","rules":{"enabled":true,"everyone":true,"users":[],"groups":[]}}"""],
            Writes);
    }

    [Fact]
    public void Public_ways_are_listed_before_installing()
    {
        var package = Package with { Rights = ["network", "public"], NewRights = ["network", "public"], Public = Ways, NewPublic = Ways };
        var dialog = Open(package);

        Assert.Equal(["Verbindungen ins Netz", "Ohne Anmeldung erreichbar", "GET /s/{key}", "POST /hook/{key}, bis 262,1 KB"], RightsIn(dialog));
        Assert.Equal(["GET /s/{key}", "POST /hook/{key}"], dialog.FindAll("dl bdi").Select(b => b.TextContent).Where(t => t.Contains('/')));
        Speak("en");
        Assert.Contains("Can be reached without signing in", Open(package).Markup);
        Assert.Contains("POST /hook/{key}, up to 262.1 KB", RightsIn(Open(package)));
    }

    /// <summary>Beim Update zählt nur, was dazukommt.</summary>
    [Fact]
    public void A_new_public_way_needs_an_admin()
    {
        var dialog = Open(Package with
        {
            Installed = "1.3.0", Rights = ["network", "public"], NewRights = ["public"], Public = [new("GET", "/s/{key}", 4096), new("GET", "/neu", 4096), new("POST", "/hook", 1_000_000)],
            NewPublic = [new("GET", "/neu", 4096), new("POST", "/hook", 1_000_000)],
        });

        Assert.Equal("Neue Rechte", dialog.Find("dt").TextContent);
        Assert.Equal(["Ohne Anmeldung erreichbar", "GET /neu", "POST /hook, bis 1 MB"], RightsIn(dialog));
        Assert.DoesNotContain("/s/{key}", dialog.Markup);
    }

    [Fact]
    public void Foreign_package_without_protection_is_marked()
    {
        Api.Overview = Api.Overview with { Protection = new(false, false, false) };

        Assert.Contains("Dieser Server kann Module nicht abschotten.", Open(Package).Markup);
        // Dem Image vertraut die Toolbox ohnehin.
        Assert.DoesNotContain("vertraust", Open(Package with { Source = PackageSource.Image }).Markup);
    }

    [Theory]
    [InlineData("de", "Diesen Code hat niemand von der Toolbox geprüft. Installiere nur, wem du vertraust.")]
    [InlineData("en", "Nobody from Toolbox has reviewed this code. Only install it if you trust the source.")]
    public void Community_package_is_marked_in_the_language_of_the_client(string language, string warning)
    {
        Speak(language);
        Api.Overview = Api.Overview with { Protection = new(false, false, false) };
        var text = Flat(Open(Foreign).Find(".paket").TextContent);
        // Erst von wem, dann die Warnung, dann dass nichts schützt.
        var places = new[] { "Community · example.com/berta/wetter", warning, language == "de" ? "nicht abschotten" : "cannot isolate modules" }
            .Select(part => text.IndexOf(part, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
    }

    [Theory]
    [InlineData("de", null, null, "Übernimmt die Daten von „Dokumente“ aus unbekannter Quelle.")]
    [InlineData("de", PackageSource.Image, null, "Übernimmt die Daten von „Dokumente“ aus der Toolbox.")]
    [InlineData("de", PackageSource.Catalog, null, "Übernimmt die Daten von „Dokumente“ aus der Toolbox.")]
    [InlineData("de", PackageSource.Upload, null, "Übernimmt die Daten von „Dokumente“ aus einem hochgeladenen Paket.")]
    [InlineData("de", PackageSource.Community, "https://example.com/carl/x", "Übernimmt die Daten von „Dokumente“ aus example.com/carl/x.")]
    [InlineData("en", null, null, "Takes over the data of “Documents” from an unknown source.")]
    [InlineData("en", PackageSource.Community, "https://example.com/carl/x", "Takes over the data of “Documents” from example.com/carl/x.")]
    public void Data_of_someone_else_is_named(string language, PackageSource? source, string? address, string sentence)
    {
        Speak(language);
        foreach (var package in new[] { Foreign, Package })
        {
            var text = Flat(Open(package with { TakesOver = new(source is { } known ? new(known, address) : null) }).Find(".paket").TextContent);
            Assert.Contains(sentence, text);
            Assert.Contains(language == "de"
                ? "Willst du das nicht, brich ab und lösche sie zuerst unter „Reste entfernter Module“."
                : "If you don’t want that, cancel and delete it first under “Data of removed modules”.", text);
        }
        Assert.DoesNotContain("Übernimmt", Open(Foreign).Markup);
        Assert.DoesNotContain("Takes over", Open(Foreign).Markup);
    }

    [Fact]
    public void Confirming_sends_address_and_taken_data()
    {
        var dialog = Open(Foreign with { TakesOver = new(new(PackageSource.Image)) });
        Button(dialog, "Installieren").Click();
        dialog.WaitForAssertion(() => Assert.Equal(1, _started));
        Assert.EndsWith(""","address":"https://example.com/berta/wetter","takesOver":{"from":{"source":"image"}}}""", Assert.Single(Writes));

        dialog = Open(Foreign with { TakesOver = new(null) });
        Button(dialog, "Installieren").Click();
        dialog.WaitForAssertion(() => Assert.Equal(2, _started));
        Assert.EndsWith(""","takesOver":{"from":null}}""", Writes.Last());

        dialog = Open(Foreign with { Installed = "1.0.0" });
        Button(dialog, "Aktualisieren").Click();
        dialog.WaitForAssertion(() => Assert.Equal(3, _started));
        Assert.EndsWith("""/update {"content":"inhalt","address":"https://example.com/berta/wetter"}""", Writes.Last());
    }

    [Fact]
    public void Texts_of_the_package_stay_text()
    {
        const string evil = "<script>alert(1)</script>\u202Egpj.exe";

        var dialog = Open(Package with
        {
            Name = evil, Description = evil, Downloads = [new(evil, evil, 1)], Roles = [new("r", evil, evil)],
        });

        Assert.Empty(dialog.FindAll("script"));
        // Name, Beschreibung, Download, Quelle und Rolle: jeder für sich, damit Umkehrzeichen nicht auf den Rest wirken.
        Assert.True(dialog.FindAll("bdi").Count(b => b.TextContent == evil) >= 5);
        Assert.Equal(
            dialog.Find(".paket").TextContent.Split(evil).Length - 1,
            dialog.FindAll("bdi").Count(b => b.TextContent == evil));
    }

    [Fact]
    public void Package_that_cannot_be_installed_has_no_button()
    {
        var dialog = Open(Package with { Error = "Braucht eine neuere Toolbox." });

        Assert.Equal("Braucht eine neuere Toolbox.", dialog.Find("[role=alert]").TextContent);
        Button(dialog, "Abbrechen").Click();
        Assert.False(HasButton(dialog, "Installieren"));
        Assert.Equal(1, _cancelled);
    }

    [Fact]
    public void Earlier_rules_are_offered_again()
    {
        Api.Overview = Api.Overview with
        {
            Leftovers = [new("dokumente", 1, new(false, false, [Anna.Id], [],
                new Dictionary<string, RoleRules> { ["bearbeiten"] = new([Anna.Id], []), ["weg"] = new([Anna.Id], []) }))],
        };
        var dialog = Open(Package);

        Button(dialog, "Installieren").Click();

        dialog.WaitForAssertion(() => Assert.EndsWith(
            $$$$$""""rules":{"enabled":true,"everyone":false,"users":["{{{{{Anna.Id}}}}}"],"groups":[],"roles":{"bearbeiten":{"users":["{{{{{Anna.Id}}}}}"],"groups":[]}}}}"""",
            Assert.Single(Writes)));
    }

    [Fact]
    public void Installing_for_nobody_asks_first()
    {
        var dialog = Open(Package);
        dialog.FindAll("input[type=radio]")[1].Change("on");

        Button(dialog, "Installieren").Click();
        Assert.Contains("Dann kann niemand das Modul benutzen.", dialog.Markup);
        Assert.Empty(Writes);

        Button(dialog, "Installieren").Click();
        dialog.WaitForAssertion(() => Assert.Single(Writes));
    }

    [Fact]
    public void Refused_installation_stays_open()
    {
        Api.WriteError = (HttpStatusCode.Conflict, "Dieses Paket liegt nicht mehr bereit.");
        var dialog = Open(Package);

        Button(dialog, "Installieren").Click();

        dialog.WaitForAssertion(() => Assert.Equal(
            "Dieses Paket liegt nicht mehr bereit.", dialog.Find("[role=alert]").TextContent));
        Assert.Equal(0, _started);
    }

    /// <summary>Nebenher: bUnit wartet sonst auf das Ende des Uploads, und das kommt erst, wenn die Uhr weiterläuft.</summary>
    private static void Choose(IRenderedComponent<PackageUpload> page, int size)
    {
        var input = page.FindComponent<InputFile>();
        _ = Task.Run(() => input.UploadFiles(InputFileContent.CreateFromBinary(new byte[size], "paket.zip")));
    }

    private const string Uploads = "/api/modules/uploads";

    private static string Part(long offset, long length) => $"PUT {Uploads}/{FakeApi.PackageId}?offset={offset} {length} Bytes";

    private static readonly string Check = $"POST {Uploads}/{FakeApi.PackageId}/check";

    [Fact]
    public void Package_is_sent_in_parts_and_checked()
    {
        Api.Checked = Package;
        var page = OpenUpload();

        Choose(page, 45_000_000);

        page.WaitForAssertion(() => Assert.Contains("installieren?", page.Markup), TimeSpan.FromSeconds(10));
        Assert.Equal(
            [
                $$"""POST {{Uploads}} {"size":45000000}""",
                Part(0, 20_000_000), Part(20_000_000, 20_000_000), Part(40_000_000, 5_000_000), Check,
            ],
            Writes);
    }

    /// <summary>Aus dem Feld liest der Browser die Datei. Verschwindet es, bricht der Upload ab.</summary>
    [Fact]
    public void Chosen_file_stays_readable_during_the_upload()
    {
        Api.Checked = Package;
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.StartsWith("PUT", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = OpenUpload();
        Assert.False(page.Find("div:has(> label.datei)").HasAttribute("hidden"));
        var input = page.FindComponent<InputFile>().Instance;

        Choose(page, 10);

        page.WaitForAssertion(() => Assert.Contains("PUT", Writes.Last()));
        Assert.Same(input, page.FindComponent<InputFile>().Instance);
        Assert.True(page.Find("div:has(> label.datei)").HasAttribute("hidden"));
        answer.SetResult();
        page.WaitForAssertion(() => Assert.Contains("installieren?", page.Markup));
        Assert.NotSame(input, page.FindComponent<InputFile>().Instance);
    }

    /// <summary>Der Teil war angekommen, nur die Antwort nicht. Danach geht es dort weiter, wo der Server steht.</summary>
    [Fact]
    public void Upload_continues_where_the_server_is()
    {
        Api.Checked = Package;
        var lost = false;
        Api.Delay = line =>
        {
            if (lost || !line.StartsWith("PUT", StringComparison.Ordinal))
                return Task.CompletedTask;
            lost = true;
            throw new HttpRequestException();
        };
        var page = OpenUpload();

        Choose(page, 25_000_000);

        for (var i = 0; i < 100 && !page.Markup.Contains("installieren?"); i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            Thread.Sleep(20);
        }
        Assert.Contains("installieren?", page.Markup);
        // Danach kleiner, falls es am Zeitlimit des Proxys lag.
        Assert.Equal([Part(0, 20_000_000), Part(0, 10_000_000), Part(20_000_000, 5_000_000)],
            Writes.Where(w => w.StartsWith("PUT", StringComparison.Ordinal)));
    }

    [Fact]
    public void Refused_upload_says_why_and_can_be_repeated()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Das Paket ist zu groß.");
        var page = OpenUpload();

        Choose(page, 10);

        page.WaitForAssertion(() => Assert.Equal("Das Paket ist zu groß.", page.Find("[role=alert]").TextContent));
        Assert.Single(page.FindAll("input[type=file]"));
    }

    [Fact]
    public void Cancelled_package_is_deleted_on_the_server()
    {
        Api.Checked = Package;
        var page = OpenUpload();
        Choose(page, 10);
        page.WaitForAssertion(() => Assert.Contains("installieren?", page.Markup));

        Button(page, "Abbrechen").Click();

        page.WaitForAssertion(() => Assert.Equal($"DELETE {Uploads}/{FakeApi.PackageId}", Writes.Last()));
        Assert.Single(page.FindAll("input[type=file]"));
    }
}
