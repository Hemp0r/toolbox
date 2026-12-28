using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Generatoren;

/// <summary>QR-Codes entstehen hier. Passwörter würfelt die Seite im Browser, davon erfährt dieser Teil nichts.</summary>
public sealed class GeneratorenModule : IModule
{
    public string Id => "generatoren";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
    }

    public void MapEndpoints(RouteGroupBuilder group)
        => group.MapPost("/qr", (QrRequest request) => Results.Ok(QrCodes.Create(request))).Produces<QrResult>();

    public void MapTools(ModuleTools tools)
        => tools.Read("generatoren_qr",
            "Creates a QR code for an address, a Wi-Fi, a contact or a text. Returns its content and the picture. Nothing is stored.",
            ([Description("address, wifi, contact or text")] string kind,
                [Description("svg (the default) or png, which is returned as Base64")] string format = "svg",
                [Description("For address: the address. https:// is added if no scheme is given")] string? address = null,
                [Description("For wifi: the name of the network")] string? network = null,
                [Description("For wifi: the password (WPA)")] string? password = null,
                [Description("For wifi: true if the network has no password")] bool open = false,
                [Description("For wifi: true if the network does not broadcast its name")] bool hidden = false,
                [Description("For contact: the full name")] string? name = null,
                [Description("For contact: phone number, optional")] string? phone = null,
                [Description("For contact: email address, optional")] string? email = null,
                [Description("For contact: company, optional")] string? company = null,
                [Description("For text: the text")] string? text = null) => format is "svg" or "png"
                    ? QrCodes.Create(
                        new QrRequest(kind, address, network, password, open, hidden, name, phone, email, company, text),
                        svg: format == "svg", png: format == "png")
                    : throw new RejectedException(T($"The format is svg or png."), field: "format"));
}
