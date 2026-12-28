using System.Text.Json.Serialization;
using Net.Codecrete.QrCodeGenerator;
using Toolbox.Abstractions;

namespace Toolbox.Generatoren;

/// <param name="Kind">Entscheidet, welche der anderen Felder zählen.</param>
/// <param name="Open">Das WLAN hat kein Passwort. Ein trotzdem genanntes zählt nicht.</param>
internal sealed record QrRequest(
    string? Kind, string? Address = null, string? Network = null, string? Password = null, bool Open = false, bool Hidden = false,
    string? Name = null, string? Phone = null, string? Email = null, string? Company = null, string? Text = null);

/// <param name="Content">Was im Code steht.</param>
/// <param name="Png">In JSON als Base64.</param>
internal sealed record QrResult(
    string Content,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Svg,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? Png);

/// <summary>Macht aus Eingaben einen QR-Code, für die Seite und für Agenten. Davon wird nichts gespeichert und nichts geloggt.</summary>
internal static class QrCodes
{
    // So viele leere Felder verlangt die Norm ringsum, sonst finden manche Kameras den Code nicht.
    private const int Border = 4;
    private const int MinPngWidth = 1000;

    public static QrResult Create(QrRequest request, bool svg = true, bool png = true)
    {
        var content = Content(request);
        var code = Encode(content);
        var width = code.Size + 2 * Border;
        return new QrResult(
            content,
            svg ? code.ToSvgString(Border) : null,
            png ? code.ToPngBitmap(Border, (MinPngWidth + width - 1) / width) : null);
    }

    private static string Content(QrRequest request) => request.Kind switch
    {
        "address" => QrContent.Address(Required(request.Address, T($"Enter an address."), "address")),
        "wifi" => Wifi(request),
        "contact" => QrContent.Contact(
            Required(request.Name, T($"Enter a name."), "name"), request.Phone, request.Email, request.Company),
        "text" => Required(request.Text, T($"Enter a text."), "text"),
        _ => throw new RejectedException(T($"The kind is address, wifi, contact or text."), field: "kind"),
    };

    private static string Wifi(QrRequest request)
    {
        // Auch Leerzeichen sind ein Name und ein Passwort.
        if (string.IsNullOrEmpty(request.Network))
            throw new RejectedException(T($"Enter the name of the Wi-Fi."), field: "network");
        if (!request.Open && string.IsNullOrEmpty(request.Password))
            throw new RejectedException(T($"Enter the password. If the Wi-Fi has none, choose “None”."), field: "password");
        return QrContent.Wifi(request.Network, request.Open ? null : request.Password, request.Hidden);
    }

    private static string Required(string? value, Texts.Text missing, string field)
        => string.IsNullOrWhiteSpace(value) ? throw new RejectedException(missing, field: field) : value;

    private static QrCode Encode(string content)
    {
        try
        {
            return QrContent.Encode(content);
        }
        catch (DataTooLongException)
        {
            throw new RejectedException(T($"This is too much for a QR code. Shorten the text."));
        }
    }
}
