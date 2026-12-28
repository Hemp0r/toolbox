using System.Text;
using System.Text.RegularExpressions;
using Net.Codecrete.QrCodeGenerator;

namespace Toolbox.Generatoren;

/// <summary>Der Text, der im QR-Code steht, in der Form, die Handys verstehen.</summary>
public static partial class QrContent
{
    /// <summary>Ergänzt <c>https://</c>, wenn kein Schema davorsteht. Ohne Schema halten Handys die Adresse für Text.</summary>
    public static string Address(string input)
    {
        var address = input.Trim();
        return address.Length == 0 || Scheme().IsMatch(address) ? address : "https://" + address;
    }

    /// <param name="password">Leer oder null heißt: Netz ohne Verschlüsselung.</param>
    public static string Wifi(string name, string? password, bool hidden)
    {
        var security = string.IsNullOrEmpty(password) ? "T:nopass" : "T:WPA";
        var key = string.IsNullOrEmpty(password) ? "" : $"P:{Mask(password, "\\;,:\"")};";
        return $"WIFI:{security};S:{Mask(name, "\\;,:\"")};{key}{(hidden ? "H:true;" : "")};";
    }

    /// <summary>Eine vCard 3.0. Leere Felder fehlen darin.</summary>
    public static string Contact(string name, string? phone, string? email, string? company)
    {
        var card = new StringBuilder("BEGIN:VCARD\r\nVERSION:3.0\r\n");
        // Welcher Teil der Nachname ist, lässt sich nicht erraten. Handys zeigen den Namen auch so richtig an.
        card.Append($"N:{MaskLine(name)};;;;\r\n");
        Add("FN", name);
        Add("TEL", phone);
        Add("EMAIL", email);
        Add("ORG", company);
        return card.Append("END:VCARD\r\n").ToString();

        void Add(string field, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                card.Append($"{field}:{MaskLine(value)}\r\n");
        }
    }

    /// <summary>
    /// Umlaute und alles andere jenseits von ASCII als UTF-8 mit Kennzeichnung. Sonst schriebe die Bibliothek Latin-1
    /// ohne, und Handys raten dann: Aus "§" wird ein japanisches Zeichen, "GRÖßE" lässt sich gar nicht lesen.
    /// </summary>
    /// <exception cref="DataTooLongException">Der Inhalt passt in keinen QR-Code.</exception>
    public static QrCode Encode(string content)
        => QrCode.EncodeTextAdvanced(
            content, QrCode.Ecc.Medium, eci: Ascii.IsValid(content) ? ECI.Automatic : ECI.UTF8);

    private static string MaskLine(string value)
        => Mask(value.Trim(), "\\,;").ReplaceLineEndings("\\n");

    private static string Mask(string value, string special)
    {
        var masked = new StringBuilder();
        foreach (var character in value)
        {
            if (special.Contains(character))
                masked.Append('\\');
            masked.Append(character);
        }
        return masked.ToString();
    }

    // "nas.local:8080" ist Rechner und Port, "tel:112" dagegen ein Schema mit Nummer.
    [GeneratedRegex(@"^([a-z][a-z0-9+.-]*://|(tel|sms|smsto|callto|sip|facetime):|[a-z][a-z0-9+.-]*:(?!\d{1,5}([/?#]|$)))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Scheme();
}
