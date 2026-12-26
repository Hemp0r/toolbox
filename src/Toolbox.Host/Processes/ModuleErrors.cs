using System.Security.Claims;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>Was Nutzer und Agenten lesen, wenn es am Modul liegt.</summary>
internal static class ModuleErrors
{
    public static RejectedException NotStarting(InstalledModule module) => new(
        $"„{module.Name}“ startet gerade nicht. Versuch es gleich noch einmal.", StatusCodes.Status503ServiceUnavailable);

    public static RejectedException StillStarting(InstalledModule module) => new(
        $"„{module.Name}“ startet noch. Versuch es gleich noch einmal.", StatusCodes.Status503ServiceUnavailable);

    public static RejectedException Updating(string name) => new(
        $"„{name}“ wird gerade aktualisiert. Versuch es gleich noch einmal.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>Entfernt oder abgeschaltet, während jemand wartete. Sonst antwortet schon die Route so.</summary>
    public static RejectedException Missing() => new("Dieses Modul gibt es hier nicht.", StatusCodes.Status404NotFound);

    public static RejectedException TooSlow(InstalledModule module) => new(
        $"„{module.Name}“ hat nicht rechtzeitig geantwortet.", StatusCodes.Status504GatewayTimeout);

    public static RejectedException Crashed(InstalledModule module) => new(
        $"„{module.Name}“ ist abgestürzt. Versuch es noch einmal.", StatusCodes.Status502BadGateway);
}

internal static class ModuleCaller
{
    /// <summary>Sagt dem Modul, für wen es arbeitet.</summary>
    /// <param name="caller">Eine der <c>Caller…</c>-Angaben aus <see cref="ModuleProtocol"/>.</param>
    /// <param name="roles">Aus <see cref="Modules.ModuleRoles"/>.</param>
    public static void AddCaller(this HttpRequestMessage request, ClaimsPrincipal user, string caller, string roles)
    {
        request.Headers.Add(ModuleProtocol.User, Claim(ToolboxClaims.UserId));
        request.Headers.Add(ModuleProtocol.UserName, Uri.EscapeDataString(Claim(ToolboxClaims.Name)));
        request.Headers.Add(ModuleProtocol.Caller, caller);
        request.Headers.Add(ModuleProtocol.Roles, roles);

        string Claim(string type) => user.FindFirstValue(type)
            ?? throw new InvalidOperationException("Ohne angemeldeten Nutzer geht keine Anfrage an ein Modul.");
    }
}
