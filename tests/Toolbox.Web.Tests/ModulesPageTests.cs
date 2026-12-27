using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class ModulesPageTests : WebTest
{
    private static readonly KnownUser Anna = new(Guid.Parse("0190a000-0000-7000-8000-00000000a001"), "anna", false);
    private static readonly KnownUser Bert = new(Guid.Parse("0190a000-0000-7000-8000-00000000b002"), "bert", false);

    private static readonly ModuleRules Open = new(true, true, [], []);

    public ModulesPageTests()
    {
        Api.User = Api.User with { Admin = true };
        Api.Overview = Api.Overview with
        {
            Modules =
            [
                new("snippets", true, null, Open),
                new("bilder", true, null, new(true, false, [Anna.Id], ["familie"])),
            ],
            Users = [Anna, Bert],
            Groups = ["familie", "freunde"],
        };
    }

    private IRenderedComponent<Modules> OpenPage()
    {
        var page = Render<Modules>();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".laden")));
        return page;
    }

    // Jedes Mal neu suchen: nach dem Zeichnen gelten alte Elemente nicht mehr.
    private static IElement Row(IRenderedComponent<Modules> page, string title)
        => page.FindAll(".kasten:not(.quellen) .zeile").Single(r => r.QuerySelector("strong")!.TextContent == title);

    private static IElement OpenRules(IRenderedComponent<Modules> page, string title)
    {
        Button(Row(page, title), "Rechte").Click();
        return Row(page, title);
    }

    private static IElement Choice(IElement row, string label)
        => row.QuerySelectorAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!;

    private static bool Has(IElement row, string label)
        => row.QuerySelectorAll("label").Any(l => l.TextContent.Trim() == label);

    // Ohne die Leerräume aus dem Quelltext der Seite.
    private static string Flat(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private IEnumerable<string> Writes => Api.Requests.Where(r => !r.StartsWith("GET", StringComparison.Ordinal));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Says_when_groups_take_effect(bool groupsEnabled)
    {
        Api.Overview = Api.Overview with { GroupsEnabled = groupsEnabled };

        var page = OpenPage();

        Assert.Equal(groupsEnabled, OpenRules(page, "Bilder").TextContent.Contains("Gruppen gelten erst ab der nächsten Anmeldung"));
    }

    [Fact]
    public void Says_that_a_module_is_being_set_up()
    {
        const string note = "wird eingerichtet";
        Api.Overview = Api.Overview with
        {
            Modules =
            [
                new("snippets", true, null, Open, Pending: true),
                new("bilder", true, "Kein Platz.", Open, Pending: true),
                new("dateien", true, null, Open with { Enabled = false }, Pending: true),
                new("dokumente", true, null, Open),
            ],
        };

        var page = OpenPage();

        Assert.Contains(note, Row(page, "Snippets").TextContent);
        Assert.Contains("Der letzte Versuch ist gescheitert", Row(page, "Bilder").TextContent);
        Assert.Contains("Kein Platz.", Row(page, "Bilder").TextContent);
        Assert.DoesNotContain(note, Row(page, "Dateien").TextContent);
        Assert.DoesNotContain(note, Row(page, "Dokumente").TextContent);
    }

    [Fact]
    public void Shows_rules_of_every_module()
    {
        Api.Overview = Api.Overview with
        {
            Modules = [.. Api.Overview.Modules, new("kaputt", false, "Laden fehlgeschlagen.", Open with { Enabled = false })],
        };

        var page = OpenPage();

        Assert.Equal(["Snippets", "Bilder", "Kaputt"], page.FindAll(".kasten:not(.quellen) .zeile strong").Select(s => s.TextContent));
        Assert.Contains("im Kern · aktiv · Zugriff: Alle", Flat(Row(page, "Snippets")));
        Assert.Contains("im Kern · aktiv · Zugriff: familie, anna", Flat(Row(page, "Bilder")));
        Assert.Contains("im Kern · abgeschaltet · Zugriff: Alle", Flat(Row(page, "Kaputt")));
        Assert.True(Choice(OpenRules(page, "Snippets"), "Alle").IsChecked());
        Assert.False(Has(Row(page, "Snippets"), "anna"));
        var images = OpenRules(page, "Bilder");
        Assert.True(Choice(images, "Auswählen").IsChecked());
        Assert.Equal((true, false), (Choice(images, "familie").IsChecked(), Choice(images, "freunde").IsChecked()));
        Assert.Equal((true, false), (Choice(images, "anna").IsChecked(), Choice(images, "bert").IsChecked()));
        Assert.Contains("Laden fehlgeschlagen.", Row(page, "Kaputt").TextContent);
    }

    [Fact]
    public void Saving_sends_the_whole_rules()
    {
        var said = Announcements();
        var page = OpenPage();
        OpenRules(page, "Bilder");
        Choice(Row(page, "Bilder"), "bert").Change(true);
        Choice(Row(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.Contains("Gespeichert", said));
        Assert.Equal(
            [$$"""PUT /api/modules/bilder/access {"enabled":true,"everyone":false,"users":["{{Anna.Id}}","{{Bert.Id}}"],"groups":[]}"""],
            Writes);
        // Die Leiste soll gleich zeigen, was nun gilt.
        page.WaitForAssertion(() => Assert.True(Services.GetRequiredService<Rights>().Loaded));
    }

    [Fact]
    public void Switching_to_everyone_keeps_the_selection()
    {
        var page = OpenPage();
        Choice(OpenRules(page, "Bilder"), "Alle").Change("on");

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.EndsWith(
            $$"""{"enabled":true,"everyone":true,"users":["{{Anna.Id}}"],"groups":["familie"]}""", Assert.Single(Writes)));
    }

    [Fact]
    public void Unknown_group_can_be_added()
    {
        var page = OpenPage();
        OpenRules(page, "Bilder");

        foreach (var name in new[] { "  nachbarn ", "", "   ", "nachbarn", "freunde" })
        {
            Row(page, "Bilder").QuerySelector("input[type=text]")!.Input(name);
            Row(page, "Bilder").QuerySelector("form")!.Submit();
        }

        Assert.Single(Row(page, "Bilder").QuerySelectorAll("label"), l => l.TextContent.Trim() == "nachbarn");
        // Wer eine bekannte eintippt, meint sie.
        Assert.True(Choice(Row(page, "Bilder"), "freunde").IsChecked());
        Button(Row(page, "Bilder"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.EndsWith(
            "\"groups\":[\"familie\",\"nachbarn\",\"freunde\"]}", Assert.Single(Writes)));
        Assert.False(Has(Row(page, "Snippets"), "nachbarn"));
    }

    [Fact]
    public void Groups_are_hidden_when_switched_off()
    {
        Api.Overview = Api.Overview with { GroupsEnabled = false };
        var page = OpenPage();

        Assert.False(Has(OpenRules(page, "Bilder"), "familie"));
        Assert.Contains("Gruppen aus Authelia sind ausgeschaltet (Auth__Groups).", Row(page, "Bilder").TextContent);
        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.EndsWith("\"groups\":[\"familie\"]}", Assert.Single(Writes)));
    }

    /// <summary>Gruppen, die niemand liest, öffnen das Modul auch für niemanden.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selecting_nobody_asks_first(bool groupsEnabled)
    {
        Api.Overview = Api.Overview with { GroupsEnabled = groupsEnabled };
        var page = OpenPage();
        Choice(OpenRules(page, "Bilder"), "anna").Change(false);
        if (groupsEnabled)
            Choice(Row(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();
        Assert.Empty(Writes);
        Assert.Contains("Dann kann niemand das Modul benutzen.", Row(page, "Bilder").TextContent);

        Button(Row(page, "Bilder"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
    }

    /// <summary>Gesperrte kommen nirgends hinein, auch mit Freigabe nicht.</summary>
    [Fact]
    public void Selecting_only_disabled_users_asks_first()
    {
        Api.Overview = Api.Overview with { Users = [Anna with { Disabled = true }, Bert] };
        var page = OpenPage();
        Choice(OpenRules(page, "Bilder"), "familie").Change(false);

        Button(Row(page, "Bilder"), "Speichern").Click();

        Assert.Empty(Writes);
        Assert.Contains("Dann kann niemand das Modul benutzen.", Row(page, "Bilder").TextContent);
    }

    [Fact]
    public void Switching_off_names_the_effect()
    {
        const string effect = "Webseite, API und KI-Agenten erreichen es dann nicht mehr. Die Daten bleiben.";
        var page = OpenPage();
        Assert.DoesNotContain(effect, page.Markup);

        Button(Row(page, "Bilder"), "Abschalten").Click();
        Assert.Contains(effect, Row(page, "Bilder").TextContent);
        Assert.Empty(Writes);
        Button(Row(page, "Bilder"), "Abschalten").Click();

        page.WaitForAssertion(() => Assert.Contains("abgeschaltet", Row(page, "Bilder").TextContent));
        Button(Row(page, "Bilder"), "Einschalten").Click();
        page.WaitForAssertion(() => Assert.Contains("aktiv", Row(page, "Bilder").TextContent));
        Assert.Equal(
            [
                $$"""PUT /api/modules/bilder/access {"enabled":false,"everyone":false,"users":["{{Anna.Id}}"],"groups":["familie"]}""",
                $$"""PUT /api/modules/bilder/access {"enabled":true,"everyone":false,"users":["{{Anna.Id}}"],"groups":["familie"]}""",
            ],
            Writes);
    }

    [Fact]
    public void Users_with_the_same_name_show_their_id()
    {
        var second = new KnownUser(Guid.Parse("0190a000-0000-7000-8000-00000000c003"), "anna", true);
        Api.Overview = Api.Overview with { Users = [Anna, second, Bert] };

        var page = OpenPage();

        Assert.True(Choice(OpenRules(page, "Bilder"), "anna …a001").IsChecked());
        Assert.False(Choice(Row(page, "Bilder"), "anna …c003 (gesperrt)").IsChecked());
        Assert.True(Has(Row(page, "Bilder"), "bert"));
    }

    [Fact]
    public void Failed_saving_keeps_the_input()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Geht nicht.");
        var page = OpenPage();
        Choice(OpenRules(page, "Bilder"), "bert").Change(true);

        Button(Row(page, "Bilder"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Geht nicht.", Row(page, "Bilder").QuerySelector("[role=alert]")!.TextContent));
        Assert.True(Choice(Row(page, "Bilder"), "bert").IsChecked());
        Assert.Null(Row(page, "Snippets").QuerySelector("[role=alert]"));
    }

    [Fact]
    public void Repeated_clicks_save_once()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = line => line.StartsWith("PUT", StringComparison.Ordinal) ? answer.Task : Task.CompletedTask;
        var page = OpenPage();
        OpenRules(page, "Snippets");

        Button(Row(page, "Snippets"), "Speichern").Click();
        page.WaitForAssertion(() => Assert.Single(Writes));
        Assert.True(Button(Row(page, "Snippets"), "Speichern").HasAttribute("disabled"));
        answer.SetResult();

        page.WaitForAssertion(() => Assert.False(Button(Row(page, "Snippets"), "Speichern").HasAttribute("disabled")));
    }

    private static readonly ModuleRole Editor = new("bearbeiten", "Bearbeiten", "Darf alles ändern.");

    private static InstalledPackage Package(string? previous = null, PackagePreview? available = null) => new(
        "Notizen", "1.0.0", PackageSource.Upload, previous, available, [], [Editor]);

    private static PackagePreview Update(IReadOnlyList<string> newRights) => new(
        "neu", "Notizen", "Merkt sich etwas.", "1.1.0", PackageSource.Image, "inhalt-2", "1.0.0",
        ["network"], [], [Editor], newRights, [], null);

    private void Install(InstalledPackage package, ModuleRules? rules = null) => Api.Overview = Api.Overview with
    {
        Modules = [new("neu", true, null, rules ?? Open, Package: package)],
    };

    private void Job(InstallStep step, string? error = null, bool done = false, string? version = "1.1.0")
        => Api.Overview = Api.Overview with { Job = new("neu", version, step, error, done) };

    /// <summary>Lässt die Uhr laufen, bis die Seite nachgefragt hat.</summary>
    private void Poll(IRenderedComponent<Modules> page, Action check)
    {
        for (var i = 0; ; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(2));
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

    [Fact]
    public void Module_in_the_core_can_only_be_switched_off()
    {
        var page = OpenPage();

        Assert.Equal(["Rechte", "Abschalten"], Row(page, "Bilder").QuerySelectorAll("button").Select(b => b.TextContent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_asks_only_for_new_rights(bool newRights)
    {
        Install(Package(available: Update(newRights ? ["network"] : [])));
        var page = OpenPage();
        Assert.Contains("Update 1.1.0 verfügbar", Row(page, "Notizen").TextContent);

        Button(Row(page, "Notizen"), "Aktualisieren").Click();

        if (newRights)
        {
            Assert.Empty(Writes);
            Assert.Contains("Neue Rechte Verbindungen ins Netz", Flat(Row(page, "Notizen")));
            // Die Regeln gelten weiter, hier fragt niemand danach.
            Assert.False(Has(Row(page, "Notizen"), "Alle"));
            Button(Row(page, "Notizen"), "Aktualisieren").Click();
        }
        page.WaitForAssertion(() => Assert.Equal(["""POST /api/modules/neu/update {"content":"inhalt-2"}"""], Writes));
    }

    [Fact]
    public void Update_that_cannot_be_installed_says_why()
    {
        Install(Package(available: Update([]) with { Error = "Braucht eine neuere Toolbox." }));

        var page = OpenPage();

        Assert.Contains("Braucht eine neuere Toolbox.", Row(page, "Notizen").TextContent);
        Assert.False(HasButton(page, "Aktualisieren"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remove_asks_and_data_needs_a_separate_tick(bool deleteData)
    {
        Install(Package());
        var page = OpenPage();

        Button(Row(page, "Notizen"), "Entfernen").Click();
        Assert.Contains("bleiben für eine spätere Installation da", Row(page, "Notizen").TextContent);
        if (deleteData)
        {
            Choice(Row(page, "Notizen"), "Auch alle Daten löschen").Change(true);
            Assert.Contains("Das lässt sich nicht zurücknehmen.", Row(page, "Notizen").TextContent);
        }
        Assert.Empty(Writes);
        Button(Row(page, "Notizen"), deleteData ? "Mit allen Daten entfernen" : "Jetzt entfernen").Click();

        page.WaitForAssertion(() => Assert.Equal(
            [$$"""POST /api/modules/neu/remove {"deleteData":{{(deleteData ? "true" : "false")}}}"""], Writes));
    }

    [Fact]
    public void Cancelled_removal_forgets_the_tick()
    {
        Install(Package());
        var page = OpenPage();
        Button(Row(page, "Notizen"), "Entfernen").Click();
        Choice(Row(page, "Notizen"), "Auch alle Daten löschen").Change(true);
        Button(Row(page, "Notizen"), "Abbrechen").Click();

        Button(Row(page, "Notizen"), "Entfernen").Click();

        Assert.False(Choice(Row(page, "Notizen"), "Auch alle Daten löschen").IsChecked());
    }

    [Fact]
    public void Going_back_asks_first()
    {
        Install(Package(previous: "0.9.0"));
        var page = OpenPage();

        Button(Row(page, "Notizen"), "Zurück auf 0.9.0").Click();
        Assert.Empty(Writes);
        Button(Row(page, "Notizen"), "Zurück auf 0.9.0").Click();

        page.WaitForAssertion(() => Assert.Equal(["POST /api/modules/neu/back"], Writes));
    }

    [Fact]
    public void Shows_progress_and_the_reason_of_a_failure()
    {
        Install(Package(previous: "0.9.0", available: Update([])));
        var said = Announcements();
        var page = OpenPage();
        Job(InstallStep.BackingUp);

        Button(Row(page, "Notizen"), "Aktualisieren").Click();

        page.WaitForAssertion(() => Assert.Contains("Daten werden gesichert", page.Find(".auftrag").TextContent));
        page.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
        // Ein zweiter Auftrag ginge jetzt nicht.
        Assert.True(Button(Row(page, "Notizen"), "Aktualisieren").HasAttribute("disabled"));
        Assert.False(HasButton(page, "Entfernen") || HasButton(page, "Zurück auf 0.9.0"));
        Job(InstallStep.Migrating);
        Poll(page, () => Assert.Contains("Daten werden umgestellt", page.Find(".auftrag").TextContent));
        Job(InstallStep.Migrating, "Die Migration ist gescheitert.", done: true);
        Poll(page, () => Assert.Contains(
            "Notizen 1.1.0 ließ sich nicht einspielen Die Migration ist gescheitert.", Flat(page.Find(".auftrag"))));
        Assert.Contains("Die Migration ist gescheitert.", said);
        Assert.True(HasButton(page, "Entfernen"));
        // Nun ändert sich nichts mehr von selbst.
        var requests = Api.Requests.Count;
        Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(requests, Api.Requests.Count);
    }

    /// <summary>Schon beim ersten Nachsehen fertig, das ist bei kleinen Paketen üblich.</summary>
    [Theory]
    [InlineData(true, "Notizen 1.1.0 läuft.")]
    [InlineData(false, "Die Toolbox wurde währenddessen neu gestartet.")]
    public void Finished_job_is_reported_once(bool known, string expected)
    {
        Install(Package(available: Update([])));
        var page = OpenPage();
        if (known)
            Job(InstallStep.Starting, done: true);

        Button(Row(page, "Notizen"), "Aktualisieren").Click();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Find(".auftrag").TextContent));
        page.WaitForAssertion(() => Assert.True(Services.GetRequiredService<Rights>().Loaded));
    }

    [Fact]
    public void Updating_a_disabled_module_does_not_say_it_runs()
    {
        Install(Package(available: Update([])), Open with { Enabled = false });
        var page = OpenPage();
        Job(InstallStep.Starting, done: true);

        Button(Row(page, "Notizen"), "Aktualisieren").Click();

        page.WaitForAssertion(() => Assert.Contains(
            "Notizen 1.1.0 ist eingespielt und bleibt abgeschaltet.", page.Find(".auftrag").TextContent));
    }

    /// <summary>Ein alter Auftrag, der gut ging, ist keine Nachricht mehr.</summary>
    [Fact]
    public void Old_job_is_not_news()
    {
        Install(Package());
        Job(InstallStep.Starting, done: true);

        Assert.Empty(OpenPage().FindAll(".auftrag"));
    }

    [Fact]
    public void Refresh_keeps_unsaved_rules()
    {
        Job(InstallStep.Waiting);
        var page = OpenPage();
        Choice(OpenRules(page, "Bilder"), "bert").Change(true);

        Job(InstallStep.Migrating);
        Poll(page, () => Assert.Contains("Daten werden umgestellt", page.Find(".auftrag").TextContent));

        Assert.True(Choice(Row(page, "Bilder"), "bert").IsChecked());
        // Abschalten nimmt Ungespeichertes nicht mit.
        Button(Row(page, "Bilder"), "Abschalten").Click();
        Button(Row(page, "Bilder"), "Abschalten").Click();
        page.WaitForAssertion(() => Assert.DoesNotContain(Bert.Id.ToString(), Assert.Single(Writes)));
        Assert.True(Choice(Row(page, "Bilder"), "bert").IsChecked());
    }

    [Fact]
    public void Polling_survives_a_restart_of_the_server()
    {
        Job(InstallStep.Waiting);
        var page = OpenPage();
        var down = true;
        Api.Delay = _ => down ? throw new HttpRequestException() : Task.CompletedTask;
        Poll(page, () => Assert.Contains("nicht erreichbar", page.Find("[role=alert]").TextContent));

        down = false;
        Job(InstallStep.Migrating);

        Poll(page, () => Assert.Contains("Daten werden umgestellt", page.Find(".auftrag").TextContent));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Roles_can_be_given_to_users_and_groups()
    {
        Install(Package(), Open with { Roles = new Dictionary<string, RoleRules> { ["bearbeiten"] = new([Anna.Id], []) } });
        var page = OpenPage();
        Button(Row(page, "Notizen"), "Rechte").Click();
        Assert.Contains("Rolle „Bearbeiten“: anna", Flat(Row(page, "Notizen")));
        Assert.Contains("Darf alles ändern.", Row(page, "Notizen").TextContent);

        Choice(Row(page, "Notizen"), "bert").Change(true);
        Choice(Row(page, "Notizen"), "familie").Change(true);
        Button(Row(page, "Notizen"), "Speichern").Click();

        page.WaitForAssertion(() => Assert.EndsWith(
            $$$$"""{"enabled":true,"everyone":true,"users":[],"groups":[],"roles":{"bearbeiten":{"users":["{{{{Anna.Id}}}}","{{{{Bert.Id}}}}"],"groups":["familie"]}}}""",
            Assert.Single(Writes)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_upload_button_when_it_is_off(bool allowed)
    {
        Api.Overview = Api.Overview with { AllowUpload = allowed };

        Assert.Equal(allowed ? 1 : 0, OpenPage().FindAll("input[type=file]").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Warns_when_the_server_cannot_protect(bool files)
    {
        Api.Overview = Api.Overview with { Protection = new(files, true, false) };

        var page = OpenPage();

        Assert.Contains($"Schutz: Dateien {(files ? "ja" : "nein")} · Netz ja · Signale nein", page.Find(".fuss").TextContent);
        Assert.Equal(!files, page.Find(".fuss").TextContent.Contains(
            "Dieser Server kann Module nicht abschotten. Ein Modul kann dann alles lesen und ändern, was die Toolbox kann."));
    }

    [Fact]
    public void Leftovers_show_their_size()
    {
        Api.Overview = Api.Overview with { Leftovers = [new("alt", 12_500_000, Open)] };
        var page = OpenPage();
        Assert.Contains("12,5 MB", Row(page, "Alt").TextContent);

        Button(Row(page, "Alt"), "Daten löschen").Click();
        Assert.Contains("Das lässt sich nicht zurücknehmen.", Row(page, "Alt").TextContent);
        Assert.Empty(Writes);
        Api.Overview = Api.Overview with { Leftovers = [] };
        Button(Row(page, "Alt"), "Daten löschen").Click();

        page.WaitForAssertion(() => Assert.DoesNotContain("Reste entfernter Module", page.Markup));
        Assert.Equal(["DELETE /api/modules/alt/data"], Writes);
    }

    [Fact]
    public void Output_is_shown_as_text()
    {
        Install(Package());
        Api.Output.AddRange(["erste", "<script>alert(1)</script>"]);
        var page = OpenPage();

        Button(Row(page, "Notizen"), "Ausgabe").Click();

        page.WaitForAssertion(() => Assert.Equal("erste\n<script>alert(1)</script>", page.Find("pre").TextContent));
        Assert.Empty(page.FindAll("script"));
    }

    [Fact]
    public void Package_from_the_image_can_be_installed()
    {
        Api.Overview = Api.Overview with { Installable = [Update([]) with { Installed = null }] };
        var page = OpenPage();

        Button(Row(page, "Notizen"), "Installieren").Click();

        Assert.Contains("Notizen 1.1.0 installieren?", Flat(page.Find(".paket h3")));
        Button(page, "Abbrechen").Click();
        Assert.Empty(page.FindAll(".paket"));
        Assert.Empty(Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_admin_right_the_page_says_so(bool setup)
    {
        Api.User = Api.User with { Admin = false, Setup = setup };

        var page = OpenPage();

        Assert.Contains("Nur Admins verwalten Module.", page.Find(".hinweis").TextContent);
        Assert.Contains("toolbox user admin <name>", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll(".kasten:not(.quellen) .zeile"));
        // Wer die Einrichtung vor sich hat, braucht keinen Befehl.
        Assert.Equal(setup, page.FindAll("a[href=setup]").Count == 1);
    }
}
