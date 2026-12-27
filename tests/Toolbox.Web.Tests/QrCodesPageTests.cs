using System.Buffers.Binary;
using System.Text;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Toolbox.Generatoren;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class QrCodesPageTests : WebTest
{
    private const string Script = "./Pages/QrCodes.razor.js";

    private readonly BunitJSModuleInterop _script;

    public QrCodesPageTests()
    {
        _script = JSInterop.SetupModule(Script);
        _script.SetupVoid("save", _ => true).SetVoidResult();
    }

    private static void Choose(IRenderedComponent<QrCodes> page, string label)
        => page.FindAll(".auswahl label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!.Change("on");

    private static void Type(IRenderedComponent<QrCodes> page, string label, string text)
        => page.FindAll("label.feld").Single(l => l.TextContent.Trim() == label)
            .QuerySelector("input, textarea")!.Input(text);

    private static string[] Fields(IRenderedComponent<QrCodes> page)
        => [.. page.FindAll("label.feld").Select(l => l.TextContent.Trim())];

    /// <summary>Was die Vorschau enthält, erkennbar daran, dass sie genau so aussieht wie ein Code mit diesem Inhalt.</summary>
    private static void AssertCode(IRenderedComponent<QrCodes> page, string content)
        => Assert.Equal(QrContent.Encode(content).ToGraphicsPath(4), page.Find("svg path").GetAttribute("d"));

    private static void AssertNoCode(IRenderedComponent<QrCodes> page)
    {
        Assert.Empty(page.FindAll("svg"));
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void Each_kind_shows_its_own_fields()
    {
        var page = Render<QrCodes>();

        Assert.Equal("QR-Code", page.Find("h1").TextContent);
        Assert.Equal(["Adresse"], Fields(page));
        Choose(page, "WLAN");
        Assert.Equal(["Name des WLANs", "Passwort"], Fields(page));
        Choose(page, "Kontakt");
        Assert.Equal(["Name", "Telefon", "E-Mail", "Firma"], Fields(page));
        Choose(page, "Text");
        Assert.Equal(["Text"], Fields(page));
    }

    /// <summary>
    /// Sonst merkt sich der Browser die Eingaben für später oder schickt sie zur Rechtschreibprüfung. Ein Feld vom
    /// Typ "password" böte er zum Speichern an.
    /// </summary>
    [Fact]
    public void Browser_keeps_nothing_that_is_typed()
    {
        var page = Render<QrCodes>();

        foreach (var kind in new[] { "Adresse", "WLAN", "Kontakt", "Text" })
        {
            Choose(page, kind);
            Assert.All(page.FindAll("label.feld input, label.feld textarea"), field =>
            {
                Assert.Equal("off", field.GetAttribute("autocomplete"));
                Assert.Equal("false", field.GetAttribute("spellcheck"));
                Assert.NotEqual("password", field.GetAttribute("type"));
            });
        }
    }

    /// <summary>
    /// Ein Feld vom Typ "email" macht aus "müller.de" selbst "xn--mller-kva.de", und die Autokorrektur auf dem Handy
    /// ändert Namen und Passwörter.
    /// </summary>
    [Fact]
    public void Browser_changes_nothing_that_is_typed()
    {
        var page = Render<QrCodes>();

        foreach (var kind in new[] { "Adresse", "WLAN", "Kontakt" })
        {
            Choose(page, kind);
            Assert.All(page.FindAll("label.feld input"), field =>
            {
                Assert.Equal("off", field.GetAttribute("autocorrect"));
                Assert.NotEqual("email", field.GetAttribute("type"));
            });
        }
    }

    [Fact]
    public void Switching_keeps_what_was_typed()
    {
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");
        Choose(page, "Text");
        Type(page, "Text", "Hallo");

        Choose(page, "Adresse");

        AssertCode(page, "https://a.de");
        Choose(page, "Text");
        AssertCode(page, "Hallo");
    }

    [Fact]
    public void Leaving_the_page_forgets_what_was_typed()
    {
        Type(Render<QrCodes>(), "Adresse", "a.de");

        AssertNoCode(Render<QrCodes>());
    }

    [Fact]
    public void Missing_input_is_named_instead_of_a_code()
    {
        var page = Render<QrCodes>();

        AssertMissing("Gib eine Adresse ein.");
        Choose(page, "WLAN");
        AssertMissing("Gib den Namen des WLANs ein.");
        Type(page, "Name des WLANs", "Heim");
        AssertMissing("Gib das Passwort ein. Hat das WLAN keins, wähle „Keine“.");
        Choose(page, "Kontakt");
        Type(page, "Firma", "Rechner");
        AssertMissing("Gib einen Namen ein.");
        Choose(page, "Text");
        Type(page, "Text", "  ");
        AssertMissing("Gib einen Text ein.");

        void AssertMissing(string expected)
        {
            AssertNoCode(page);
            Assert.Equal(expected, page.Find(".fehlt").TextContent);
        }
    }

    [Fact]
    public void Typing_changes_the_code_and_shows_the_completed_address()
    {
        var page = Render<QrCodes>();

        Type(page, "Adresse", "nas.local:8080");

        AssertCode(page, "https://nas.local:8080");
        Assert.Equal("https://nas.local:8080", page.Find(".inhalt").TextContent);
        Type(page, "Adresse", "nas.local:8081");
        AssertCode(page, "https://nas.local:8081");
        Assert.Empty(page.FindAll(".fehlt"));
    }

    [Fact]
    public void Wifi_never_shows_the_password_below_the_code()
    {
        var page = Render<QrCodes>();
        Choose(page, "WLAN");
        Type(page, "Name des WLANs", "Büro;1");
        Type(page, "Passwort", "streng;geheim");
        AssertCode(page, """WIFI:T:WPA;S:Büro\;1;P:streng\;geheim;;""");
        Assert.Equal("WLAN „Büro;1“ mit Passwort", page.Find(".inhalt").TextContent);

        page.Find("input[type=checkbox]").Change(true);

        AssertCode(page, """WIFI:T:WPA;S:Büro\;1;P:streng\;geheim;H:true;;""");
        Assert.Equal("WLAN „Büro;1“ mit Passwort, versteckt", page.Find(".inhalt").TextContent);
        Assert.DoesNotContain("geheim", page.Find("svg").OuterHtml);
    }

    [Fact]
    public void Wifi_without_encryption_leaves_out_a_typed_password()
    {
        var page = Render<QrCodes>();
        Choose(page, "WLAN");
        Type(page, "Name des WLANs", "Gast");
        Type(page, "Passwort", "geheim");

        Choose(page, "Keine");

        Assert.Equal(["Name des WLANs"], Fields(page));
        AssertCode(page, "WIFI:T:nopass;S:Gast;;");
        Assert.Equal("WLAN „Gast“ ohne Passwort", page.Find(".inhalt").TextContent);
        Choose(page, "WPA");
        AssertCode(page, "WIFI:T:WPA;S:Gast;P:geheim;;");
    }

    [Fact]
    public void Contact_needs_only_a_name()
    {
        var page = Render<QrCodes>();
        Choose(page, "Kontakt");

        Type(page, "Name", "Ada");

        AssertCode(page, QrContent.Contact("Ada", null, null, null));
        Type(page, "Telefon", "+49 123");
        Type(page, "E-Mail", "ada@example.com");
        Type(page, "Firma", "Rechner");
        AssertCode(page, QrContent.Contact("Ada", "+49 123", "ada@example.com", "Rechner"));
        Assert.Equal("Ada, +49 123, ada@example.com, Rechner", page.Find(".inhalt").TextContent);
    }

    [Fact]
    public void Too_much_text_is_explained()
    {
        var page = Render<QrCodes>();
        Choose(page, "Text");

        Type(page, "Text", new string('ä', 5000));

        AssertNoCode(page);
        Assert.Equal("Das ist zu viel für einen QR-Code. Kürze den Text.", page.Find("[role=alert]").TextContent);
        Type(page, "Text", "kurz");
        AssertCode(page, "kurz");
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Code_is_black_on_white_and_has_a_name()
    {
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");

        var code = page.Find("svg");

        Assert.Equal("img", code.GetAttribute("role"));
        Assert.Equal("Vorschau des QR-Codes", code.GetAttribute("aria-label"));
        Assert.Equal("#FFFFFF", code.QuerySelector("rect")!.GetAttribute("fill"));
        Assert.Equal("#000000", code.QuerySelector("path")!.GetAttribute("fill"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2300)]
    public void Png_is_at_least_1000_pixels_wide(int length)
    {
        var page = Render<QrCodes>();
        Choose(page, "Text");
        Type(page, "Text", new string('a', length));

        Button(page, "Als PNG speichern").Click();

        var arguments = _script.Invocations["save"].Single().Arguments;
        var png = Assert.IsType<byte[]>(arguments[0]);
        Assert.Equal("\u0089PNG", Encoding.Latin1.GetString(png, 0, 4));
        // Breite und Höhe stehen am Anfang jeder PNG-Datei.
        Assert.InRange(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), 1000, 2000);
        Assert.Equal(["image/png", "qr-code.png"], arguments.Skip(1));
    }

    [Fact]
    public void Svg_contains_the_code_with_a_border()
    {
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");

        Button(page, "Als SVG speichern").Click();

        var arguments = _script.Invocations["save"].Single().Arguments;
        Assert.Equal(
            QrContent.Encode("https://a.de").ToSvgString(4),
            Encoding.UTF8.GetString(Assert.IsType<byte[]>(arguments[0])));
        Assert.Equal(["image/svg+xml", "qr-code.svg"], arguments.Skip(1));
    }

    [Fact]
    public void Failed_saving_is_explained()
    {
        _script.SetupVoid("save", _ => true).SetException(new JSException("nein"));
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");

        Button(page, "Als PNG speichern").Click();

        Assert.Equal(
            "Das Speichern hat nicht geklappt. Lade die Seite neu und versuch es noch einmal.",
            page.Find("[role=alert]").TextContent);
        // Die Meldung gehört zum alten Code.
        Type(page, "Adresse", "b.de");
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Script_that_does_not_load_breaks_only_saving()
    {
        Services.AddSingleton<IJSRuntime>(new WithoutScripts());
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");
        AssertCode(page, "https://a.de");

        Button(page, "Als SVG speichern").Click();

        Assert.StartsWith("Das Speichern hat nicht geklappt.", page.Find("[role=alert]").TextContent);
    }

    [Fact]
    public void Nothing_is_sent()
    {
        var page = Render<QrCodes>();
        Type(page, "Adresse", "a.de");
        Button(page, "Als PNG speichern").Click();

        Assert.Empty(Api.Requests);
        Assert.Equal("http://localhost/", Address);
    }

    private sealed class WithoutScripts : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => ValueTask.FromException<TValue>(new JSException("nein"));

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => ValueTask.FromException<TValue>(new JSException("nein"));
    }
}
