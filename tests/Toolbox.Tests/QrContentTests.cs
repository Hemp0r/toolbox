using Net.Codecrete.QrCodeGenerator;
using Toolbox.Generatoren;

namespace Toolbox.Tests;

public sealed class QrContentTests
{
    [Theory]
    [InlineData(" example.com ", "https://example.com")]
    [InlineData("example.com/a?b=c:d", "https://example.com/a?b=c:d")]
    [InlineData("example.com/?u=http://a.de", "https://example.com/?u=http://a.de")]
    // Vor dem Doppelpunkt steht hier ein Rechner, kein Schema.
    [InlineData("nas.local:8080", "https://nas.local:8080")]
    [InlineData("localhost:3000/a", "https://localhost:3000/a")]
    [InlineData("192.0.2.4:80", "https://192.0.2.4:80")]
    [InlineData("http://a.de", "http://a.de")]
    [InlineData("HTTPS://A.DE", "HTTPS://A.DE")]
    [InlineData("mailto:a@b.de", "mailto:a@b.de")]
    [InlineData("tel:+49123", "tel:+49123")]
    [InlineData("tel:112", "tel:112")]
    [InlineData("sms:12345", "sms:12345")]
    [InlineData("  ", "")]
    public void Address_gets_a_scheme_only_if_it_has_none(string input, string expected)
        => Assert.Equal(expected, QrContent.Address(input));

    [Theory]
    [InlineData("Büro;1", "a\\b:c,d\"e", false, """WIFI:T:WPA;S:Büro\;1;P:a\\b\:c\,d\"e;;""")]
    [InlineData("Gast", null, true, "WIFI:T:nopass;S:Gast;H:true;;")]
    [InlineData("Gast", "", false, "WIFI:T:nopass;S:Gast;;")]
    // Leerzeichen am Rand gehören zum Namen und zum Passwort.
    [InlineData(" Heim ", " geheim ", true, "WIFI:T:WPA;S: Heim ;P: geheim ;H:true;;")]
    public void Wifi_masks_special_characters(string name, string? password, bool hidden, string expected)
        => Assert.Equal(expected, QrContent.Wifi(name, password, hidden));

    [Fact]
    public void Contact_is_a_vcard_with_all_fields()
        => Assert.Equal(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Ada Lovelace;;;;\r\nFN:Ada Lovelace\r\nTEL:+49 123\r\n"
                + "EMAIL:ada@example.com\r\nORG:Rechner\r\nEND:VCARD\r\n",
            QrContent.Contact(" Ada Lovelace ", "+49 123", "ada@example.com", "Rechner"));

    [Fact]
    public void Contact_leaves_out_empty_fields_and_masks_the_rest()
        => Assert.Equal(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:A\\\\B\\, C\\;D;;;;\r\nFN:A\\\\B\\, C\\;D\r\n"
                + "ORG:Eins\\nZwei\\nDrei\r\nEND:VCARD\r\n",
            QrContent.Contact("A\\B, C;D", null, "  ", "Eins\r\nZwei\nDrei"));

    public static TheoryData<string> Contents =>
    [
        QrContent.Address("example.com/grüße"),
        QrContent.Wifi("Büro;1", "a\\b:c,d\"e;", true),
        QrContent.Contact("Jürgen Groß 🎄", "+49 123", "j@example.com", "Bäcker, Söhne; Co"),
        "Grüße 🎄",
        // Leser hielten das ohne Angabe des Zeichensatzes für Japanisch.
        QrContent.Wifi("Heim", "Geheim§§§", false),
        QrContent.Wifi("FÜßE", "GRÖßE2026", false),
        QrContent.Contact("Jörg", null, null, "GRÖßE"),
        "20 °C, § 5 BGB, 5 µm, ½ Liter, m²",
        "ÄÖÜ",
        "Straße",
    ];

    [Theory]
    [MemberData(nameof(Contents))]
    public void Every_kind_can_be_read_by_another_reader(string content)
        => Assert.Equal(content, QrReader.Read(QrContent.Encode(content)));

    /// <summary>Einfache Lesegeräte verstehen die Angabe des Zeichensatzes nicht; ohne Umlaute braucht sie niemand.</summary>
    [Fact]
    public void Plain_text_does_not_name_its_encoding()
    {
        const string content = "https://example.com/a?b=c";

        Assert.Equal(
            QrCode.EncodeText(content, QrCode.Ecc.Medium).ToGraphicsPath(), QrContent.Encode(content).ToGraphicsPath());
    }
}
