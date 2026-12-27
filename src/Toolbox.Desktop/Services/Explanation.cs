using Toolbox.Client;

namespace Toolbox.Desktop.Services;

/// <summary>Was ein Fehler für jemanden bedeutet, der sich mit einem Token anmeldet.</summary>
public static class Explanation
{
    public static string Of(ToolboxException error) => error.Error switch
    {
        ToolboxError.NotSignedIn => T($"The token has expired or was revoked. Reconnect the app."),
        ToolboxError.Forbidden =>
            T($"You do not have access to snippets, or the token is not valid for the module “snippets”."),
        // Von einem einzelnen Snippet ist hier nie die Rede, das erklärt schon Actions.
        ToolboxError.NotFound => T($"The module “snippets” is not running on Toolbox."),
        ToolboxError.Unreachable when error.InnerException is HttpRequestException http => http.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError =>
                T($"The Toolbox address cannot be found. Are you connected to the network?"),
            HttpRequestError.SecureConnectionError =>
                T($"Toolbox has no valid certificate, so nothing was transmitted."),
            _ => T($"{error.Message} Are you connected to the network?"),
        },
        _ => error.Message,
    };
}
