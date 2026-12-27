using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Der Katalog auf der Seite „Module“.</summary>
public sealed class CatalogPageTests : WebTest
{
    private static readonly ModuleRules Open = new(true, true, [], []);
    private static readonly CatalogOffer Weather = new("wetter", "Wetter", "Wetter für deinen Ort", null, "1.4.0", 4_000_000, null, null);
    private static readonly CatalogOffer Notes = new("notizen", "Notizen", "Merkt sich etwas.", null, "1.1.0", 2_000_000, "1.0.0", null);

    public CatalogPageTests()
    {
        Api.User = Api.User with { Admin = true };
        Show(Weather);
    }

    private SourceView Own => new(null, false, "Katalog der Toolbox", Clock.GetUtcNow(), null, [], []);

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Fact]
    public void New_modules_from_image_and_catalog_are_one_list()
    {
        Show(Weather, Weather with { Id = "aetna", Name = "Ätna" }, Weather with { Id = "zeit", Name = "Zeit", Version = "2.0.0" });
        Api.Overview = Api.Overview with
        {
            Installable = [Package("ping", "Ping", "1.0.0", PackageSource.Image), Package("zeit", "Zeit", "1.0.0", PackageSource.Image)],
        };

        var page = OpenPage();

        Assert.Equal(["Ätna", "Ping", "Wetter", "Zeit"], page.FindAll(".kasten:not(.quellen) .zeile strong").Select(name => name.TextContent));
        Assert.Contains("Wetter1.4.0 Wetter für deinen Ort Katalog der Toolbox, 4 MB", Flat(Row(page, "Wetter")));
        Assert.Contains("mit der Toolbox geliefert", Flat(Row(page, "Ping")));
        // Beide haben es: Die höhere Version zählt.
        Assert.Contains("2.0.0", Flat(Row(page, "Zeit")));
    }

    [Fact]
    public void Package_is_loaded_shown_and_installed()
    {
        var said = Announcements();
        Api.OnLoad = catalog => catalog with { Load = new("wetter", null, "1.4.0", 1_600_000, 4_000_000, null, null) };
        var page = OpenPage();

        Button(Row(page, "Wetter"), "Ansehen").Click();

        page.WaitForAssertion(() => Assert.Contains("Wird geladen … 40 %", Flat(Row(page, "Wetter"))));
        Assert.Equal(["""POST /api/modules/catalog/load {"id":"wetter","version":"1.4.0"}"""], Writes);
        Assert.Contains("Wird geladen", said);
        Assert.Equal(["Abbrechen"], Row(page, "Wetter").QuerySelectorAll("button").Select(button => button.TextContent.Trim()));

        Load(received: 4_000_000);
        Poll(page, () => Assert.Contains("Wird geprüft", Flat(Row(page, "Wetter"))));
        Load(package: Package("wetter", "Wetter", "1.4.0", PackageSource.Catalog));
        Poll(page, () => Assert.Contains("Wetter 1.4.0 installieren?", Flat(page.Find(".paket h3"))));
        Assert.Contains("Herkunft Katalog der Toolbox", Flat(page.Find(".paket")));
        Assert.DoesNotContain("vertraust", page.Markup);
        // Der Fokus springt zur Rückfrage, denn der Knopf ist weg.
        Assert.Equal(1, JSInterop.Invocations.Count(call => call.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase)));

        Button(page, "Installieren").Click();
        page.WaitForAssertion(() => Assert.Contains(Writes, write => write.StartsWith("""POST /api/modules/wetter/install {"content":"inhalt-wetter",""")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelling_brings_the_button_back(bool ready)
    {
        Api.OnLoad = catalog => catalog with
        {
            Load = new("wetter", null, "1.4.0", 0, 4_000_000, null, ready ? Package("wetter", "Wetter", "1.4.0", PackageSource.Catalog) : null),
        };
        var page = OpenPage();
        Button(Row(page, "Wetter"), "Ansehen").Click();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Abbrechen")));

        Button(page, "Abbrechen").Click();

        page.WaitForAssertion(() => Assert.True(HasButton(page, "Ansehen")));
        Assert.Equal("DELETE /api/modules/catalog/load?id=wetter&version=1.4.0", Writes.Last().Trim());
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Failed_package_says_why_and_can_be_repeated()
    {
        Api.OnLoad = catalog => catalog with { Load = new("wetter", null, "1.4.0", 0, 4_000_000, "Keine <b>Verbindung</b>.", null) };
        var page = OpenPage();
        Button(Row(page, "Wetter"), "Ansehen").Click();
        page.WaitForAssertion(() => Assert.Equal("Keine <b>Verbindung</b>.", Row(page, "Wetter").QuerySelector("[role=alert]")!.TextContent));

        Load();
        Api.OnLoad = catalog => catalog with { Load = new("wetter", null, "1.4.0", 0, 4_000_000, null, null) };
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Noch einmal versuchen")));
        Button(page, "Noch einmal versuchen").Click();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Abbrechen")));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Refused_request_says_why()
    {
        Api.WriteError = (HttpStatusCode.Conflict, "Diese Version bietet der Katalog nicht mehr an.");
        var page = OpenPage();
        Button(Row(page, "Wetter"), "Ansehen").Click();
        page.WaitForAssertion(() => Assert.Contains("nicht mehr an", Row(page, "Wetter").QuerySelector("[role=alert]")!.TextContent));
    }

    [Fact]
    public void Loaded_package_survives_reloading_the_page_without_moving_the_focus()
    {
        Load(package: Package("wetter", "Wetter", "1.4.0", PackageSource.Catalog));
        var page = OpenPage();
        Assert.Contains("Wetter 1.4.0 installieren?", Flat(page.Find(".paket h3")));
        Assert.DoesNotContain(JSInterop.Invocations, call => call.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Two_rows_do_not_share_a_dialog()
    {
        Show(Weather, Weather with { Id = "ping", Name = "Ping" });
        Load("ping", package: Package("ping", "Ping", "1.4.0", PackageSource.Catalog));
        var page = OpenPage();
        Assert.Single(page.FindAll(".paket"));
        Assert.Equal(["Ansehen"], Row(page, "Wetter").QuerySelectorAll("button").Select(button => button.TextContent.Trim()));
    }

    /// <summary>Dieselbe ID aus zwei Repositories: Angesehen wird genau das eine.</summary>
    [Fact]
    public void Same_id_from_two_addresses_stays_apart()
    {
        const string berta = "https://github.com/berta/wetter", carl = "https://example.com/carl/wetter";
        Show(Weather with { Address = berta }, Weather with { Address = carl, Version = "1.4.0" });
        Api.OnLoad = catalog => catalog with
        {
            Load = new("wetter", carl, "1.4.0", 0, 9, null,
                Package("wetter", "Wetter", "1.4.0", PackageSource.Community) with { Address = carl }),
        };
        var page = OpenPage();
        IElement RowOf(string address) => page.FindAll(".kasten:not(.quellen) .zeile").Single(row => row.TextContent.Contains(address) && row.TextContent.Contains("Wetter"));
        Assert.Contains("Community · github.com/berta/wetter, 4 MB", Flat(RowOf("berta")));

        Button(RowOf("carl"), "Ansehen").Click();

        page.WaitForAssertion(() => Assert.Contains("Herkunft Community · example.com/carl/wetter", Flat(page.Find(".paket"))));
        Assert.Equal(["""POST /api/modules/catalog/load {"id":"wetter","version":"1.4.0","address":"https://example.com/carl/wetter"}"""], Writes);
        Assert.Single(page.FindAll(".paket"));
        Assert.True(Offers(RowOf("berta"), "Ansehen"));
        Button(page.Find(".paket"), "Abbrechen").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".paket")));
        Assert.Equal("DELETE /api/modules/catalog/load?id=wetter&version=1.4.0&address=https%3A%2F%2Fexample.com%2Fcarl%2Fwetter", Writes.Last().Trim());
    }

    [Fact]
    public void Running_job_is_named_after_the_confirmed_package()
    {
        const string berta = "https://example.com/berta", carl = "https://example.com/carl";
        Show(Weather with { Address = berta, Name = "Aaa" }, Weather with { Address = carl });
        Api.Overview = Api.Overview with
        {
            Catalog = Api.Overview.Catalog with
            {
                Load = new("wetter", carl, "1.4.0", 9, 9, null, Package("wetter", "Wetter", "1.4.0", PackageSource.Community) with { Address = carl }),
            },
        };
        var page = OpenPage();
        Api.Overview = Api.Overview with
        {
            Job = new("wetter", "1.4.0", InstallStep.Preparing, null, false), Catalog = Api.Overview.Catalog with { Load = null },
        };
        Button(page, "Installieren").Click();
        page.WaitForAssertion(() => Assert.Contains("Wetter 1.4.0", Flat(page.Find(".meldung"))));
        Assert.DoesNotContain("Aaa", page.Find(".meldung").TextContent);
    }

    [Fact]
    public void Refused_id_from_an_address_does_not_replace_the_image()
    {
        Show(Weather with { Address = "https://example.com/x", Version = null, Note = "Die ID „wetter“ gehört zur Toolbox." });
        Api.Overview = Api.Overview with { Installable = [Package("wetter", "Wetter", "1.0.0", PackageSource.Image)] };
        var page = OpenPage();
        Assert.Equal(2, page.FindAll(".kasten:not(.quellen) .zeile strong").Count(name => name.TextContent == "Wetter"));
        Assert.True(HasButton(page, "Installieren"));
        Assert.False(HasButton(page, "Ansehen"));
        Assert.Contains("gehört zur Toolbox", page.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Card_names_the_address(bool updates)
    {
        Install(new InstalledPackage("Notizen", "1.0.0", PackageSource.Community, null, null, [], [], "https://example.com/n", updates));
        var row = Flat(Row(OpenPage(), "Notizen"));
        Assert.Contains("aus example.com/n", row);
        Assert.Equal(!updates, row.Contains("aus example.com/n · ohne Updates"));
    }

    [Fact]
    public void Losing_the_connection_while_loading_recovers()
    {
        Api.OnLoad = catalog => catalog with { Load = new("wetter", null, "1.4.0", 0, 4_000_000, null, null) };
        var page = OpenPage();
        Button(Row(page, "Wetter"), "Ansehen").Click();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Abbrechen")));

        Api.Fails = (HttpStatusCode.BadGateway, "");
        Poll(page, () => Assert.NotEmpty(page.FindAll("[role=alert]")));
        Api.Fails = null;
        Load(package: Package("wetter", "Wetter", "1.4.0", PackageSource.Catalog));
        Poll(page, () => Assert.NotEmpty(page.FindAll(".paket")));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Update_stands_at_the_module()
    {
        Show(Notes);
        Install(new InstalledPackage("Notizen", "1.0.0", PackageSource.Catalog, null, null, [], []));
        var page = OpenPage();

        Assert.Empty(page.FindAll("#weitere"));
        var row = Row(page, "Notizen");
        Assert.Contains("Update 1.1.0 verfügbar, 2 MB", Flat(row));
        Assert.False(Offers(row, "Aktualisieren"));

        Load("notizen", package: Package("notizen", "Notizen", "1.1.0", PackageSource.Catalog) with { Installed = "1.0.0" });
        page = OpenPage();
        Assert.Contains("Notizen von 1.0.0 auf 1.1.0 aktualisieren?", Flat(page.Find(".paket h3")));
        Button(page.Find(".paket"), "Aktualisieren").Click();
        page.WaitForAssertion(() => Assert.Contains("""POST /api/modules/notizen/update {"content":"inhalt-notizen"}""", Writes));
    }

    [Fact]
    public void Update_from_the_image_stays_as_it_is_unless_the_catalog_has_more()
    {
        var image = Package("notizen", "Notizen", "1.0.5", PackageSource.Image) with { Installed = "1.0.0" };
        Show(Notes with { Version = null, Note = "1.5.0 braucht Vertrag 1.2" });
        Install(new InstalledPackage("Notizen", "1.0.0", PackageSource.Image, null, image, [], []));
        var row = Row(OpenPage(), "Notizen");
        Assert.True(Offers(row, "Aktualisieren"));
        Assert.False(Offers(row, "Ansehen"));
        Assert.Contains("1.5.0 braucht Vertrag 1.2", row.TextContent);

        Show(Notes);
        row = Row(OpenPage(), "Notizen");
        Assert.False(Offers(row, "Aktualisieren"));
        Assert.True(Offers(row, "Ansehen"));
        Assert.DoesNotContain("1.0.5", row.TextContent);
    }

    /// <summary>Was mit der Toolbox kam, liegt schon auf dem Server und braucht kein Internet.</summary>
    [Theory]
    [InlineData("Katalog nicht erreichbar", true)]
    [InlineData("Paket nicht geladen", true)]
    [InlineData("anderes Paket nicht geladen", false)]
    [InlineData("Paket trotzdem da", false)]
    public void Unreachable_catalog_does_not_hide_the_package_in_the_image(string state, bool both)
    {
        Show(Weather, Notes);
        Install(new InstalledPackage("Notizen", "1.0.0", PackageSource.Image, null,
            Package("notizen", "Notizen", "1.0.5", PackageSource.Image) with { Installed = "1.0.0" }, [], []));
        Api.Overview = Api.Overview with { Installable = [Package("wetter", "Wetter", "1.0.0", PackageSource.Image)] };
        foreach (var id in new[] { "wetter", "notizen" })
        {
            var package = state == "Paket trotzdem da" ? Package(id, "X", "1.4.0", PackageSource.Catalog) : null;
            Api.Overview = Api.Overview with
            {
                Catalog = Api.Overview.Catalog with
                {
                    Sources = [Own with { Error = state is "Katalog nicht erreichbar" or "Paket trotzdem da" ? "Keine Verbindung." : null }],
                    Load = state == "Katalog nicht erreichbar" ? null
                        : new(state.StartsWith("anderes", StringComparison.Ordinal) ? "ping" : id, null, "1.4.0", 0, 9, package is null ? "Keine Verbindung." : null, package),
                },
            };

            var page = OpenPage();

            Assert.Equal(both, HasButton(page, id == "wetter" ? "Installieren" : "Aktualisieren") && package is null);
            Assert.Equal(package is null ? 0 : 1, page.FindAll(".paket").Count);
            if (id == "wetter")
                Assert.Equal((both ? 2 : 1) - (package is null ? 0 : 1),
                    page.FindAll(".kasten:not(.quellen) .zeile strong").Count(name => name.TextContent == "Wetter"));
            if (both)
                Assert.True(HasButton(page, "Ansehen") || HasButton(page, "Noch einmal versuchen"));
        }
    }

    [Fact]
    public void Module_that_does_not_run_here_explains_itself()
    {
        Show(Weather with { Version = null, Size = 0, Note = "2.0.0 braucht Vertrag 2.0" });
        var row = Row(OpenPage(), "Wetter");
        Assert.Contains("2.0.0 braucht Vertrag 2.0", row.TextContent);
        Assert.Empty(row.QuerySelectorAll("button"));
    }

    [Fact]
    public void Text_from_the_catalog_stays_text()
    {
        const string evil = "<img src=x onerror=alert(1)>\u202Egpj.exe";
        Show(Weather with { Name = evil, Description = evil });
        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Sources = [Own with { Problems = [evil], Error = evil }] } };
        var page = OpenPage();
        Assert.Empty(page.FindAll("img"));
        // Jeder für sich, damit Umkehrzeichen nicht auf den Rest wirken.
        Assert.Equal(4, page.FindAll("bdi").Count(text => text.TextContent == evil));
        Assert.Equal(4, string.Concat(page.Nodes.Select(node => node.TextContent)).Split(evil).Length - 1);
    }

    [Fact]
    public void Asking_now_shows_the_result_and_the_number()
    {
        var said = Announcements();
        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Sources = [Own with { FetchedAt = Clock.GetUtcNow().AddHours(-3) }], Offers = [] } };
        Api.OnRefresh = catalog => catalog with { Sources = [Own], Offers = [Weather] };
        var page = OpenPage();
        Assert.Contains("Katalog der Toolbox zuletzt gefragt vor 3 Std.", Flat(page.Find(".quellen")));

        Button(page, "Nach Updates suchen").Click();

        page.WaitForAssertion(() => Assert.Contains("1 Modul oder Update verfügbar", said));
        Assert.Contains("gerade eben", page.Find(".quellen").TextContent);
        Assert.NotNull(Row(page, "Wetter"));
        Assert.True(Services.GetRequiredService<Rights>().Loaded);
    }

    [Fact]
    public void Unreachable_catalog_keeps_the_offers_and_says_why()
    {
        Api.OnRefresh = catalog => catalog with { Sources = [Own with { Error = "Keine Verbindung." }] };
        var page = OpenPage();
        Button(page, "Nach Updates suchen").Click();
        page.WaitForAssertion(() => Assert.Contains("Keine Verbindung.", page.Find(".quellen").TextContent));
        Assert.NotNull(Row(page, "Wetter"));
    }

    [Fact]
    public void Failed_request_is_announced()
    {
        Api.WriteError = (HttpStatusCode.Conflict, "Kaputt.");
        var page = OpenPage();
        Button(page, "Nach Updates suchen").Click();
        page.WaitForAssertion(() => Assert.Equal("Kaputt.", page.Find(".quellen [role=alert]").TextContent));
    }

    /// <summary>Beim Abbrechen kann das Angebot schon anders aussehen oder ganz weg sein.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Focus_has_a_place_when_the_button_is_gone(bool rowStays)
    {
        Show(Weather, Weather with { Id = "ping", Name = "Ping" });
        Load(package: Package("wetter", "Wetter", "1.4.0", PackageSource.Catalog));
        var page = OpenPage();
        Api.OnDrop = catalog => catalog with
        {
            Load = null,
            Offers = [.. catalog.Offers.Where(offer => offer.Id == "ping" || rowStays).Select(offer =>
                offer.Id == "ping" ? offer : offer with { Version = null, Note = "2.0.0 braucht Vertrag 2.0" })],
        };

        Button(page, "Abbrechen").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".paket")));
        page.WaitForAssertion(() => Assert.Equal(
            // Nach dem zweiten Zeichnen kennt bUnit die Kennung am Element nicht mehr.
            typeof(Modules).GetField("_moreHeading", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(page.Instance),
            JSInterop.VerifyFocusAsyncInvoke().Arguments[0]));
    }

    [Fact]
    public void Missing_entries_and_a_switched_off_catalog_are_named()
    {
        Api.Overview = Api.Overview with
        {
            Catalog = Api.Overview.Catalog with { Sources = [Own with { FetchedAt = null, Problems = ["„kaputt“: \"name\" ist ungültig."] }] },
        };
        var foot = OpenPage().Find(".quellen");
        Assert.Contains("noch nicht gefragt", foot.TextContent);
        Assert.Contains("1 Eintrag ist fehlerhaft", foot.QuerySelector("summary")!.TextContent);
        Assert.Contains("kaputt", foot.QuerySelector("details li")!.TextContent);

        Api.Overview = Api.Overview with { Catalog = Api.Overview.Catalog with { Sources = [] } };
        var page = OpenPage();
        Assert.Contains("Modules__Catalog=true", page.Find(".quellen").TextContent);
        Assert.False(HasButton(page, "Nach Updates suchen"));
    }

    private IRenderedComponent<Modules> OpenPage()
    {
        var page = Render<Modules>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    private static IElement Row(IRenderedComponent<Modules> page, string title)
        => page.FindAll(".kasten:not(.quellen) .zeile").Single(row => row.QuerySelector("strong")?.TextContent == title);

    private static bool Offers(IElement row, string label)
        => row.QuerySelectorAll("button").Any(button => button.TextContent.Trim() == label);

    private static string Flat(IElement element)
        => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static PackagePreview Package(string id, string name, string version, PackageSource source) => new(
        id, name, "Beschreibung", version, source, $"inhalt-{id}", null, [], [], [], [], [], null);

    private void Show(params CatalogOffer[] offers)
        => Api.Overview = Api.Overview with { Catalog = new(true, [Own], offers, null, null) };

    private void Install(InstalledPackage package)
        => Api.Overview = Api.Overview with { Modules = [new("notizen", true, null, Open, Package: package)] };

    /// <summary>So steht es gerade auf dem Server.</summary>
    private void Load(string id = "wetter", long received = 0, PackagePreview? package = null) => Api.Overview = Api.Overview with
    {
        Catalog = Api.Overview.Catalog with { Load = new(id, null, "1.4.0", received, 4_000_000, null, package) },
    };

    /// <summary>Lässt die Uhr laufen, bis die Seite nachgefragt hat.</summary>
    private void Poll(IRenderedComponent<Modules> page, Action check)
    {
        for (var i = 0; ; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(0.5));
            try
            {
                page.WaitForAssertion(check, TimeSpan.FromMilliseconds(200));
                return;
            }
            catch (Bunit.Extensions.WaitForHelpers.WaitForFailedException) when (i < 20)
            {
            }
        }
    }
}
