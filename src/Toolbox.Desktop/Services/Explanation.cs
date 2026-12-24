using Toolbox.Client;

namespace Toolbox.Desktop.Services;

/// <summary>Was ein Fehler für jemanden bedeutet, der sich mit einem Token anmeldet.</summary>
public static class Explanation
{
    public static string Of(ToolboxException error) => error.Error switch
    {
        ToolboxError.NotSignedIn =>
            "Das Token ist falsch oder abgelaufen. Trage in den Einstellungen ein neues ein.",
        ToolboxError.Forbidden => "Das Token gilt nicht für Snippets. Erstelle eines mit dem Modul „snippets“.",
        // Von einem einzelnen Snippet ist hier nie die Rede, das erklärt schon Actions.
        ToolboxError.NotFound => "Auf der Toolbox läuft das Modul „snippets“ nicht.",
        ToolboxError.Unreachable when error.InnerException is HttpRequestException http => http.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError =>
                "Die Adresse der Toolbox ist nicht zu finden. Besteht eine Verbindung zum Netz?",
            HttpRequestError.SecureConnectionError =>
                "Die Toolbox hat kein gültiges Zertifikat, deshalb wurde nichts übertragen.",
            _ => $"{error.Message} Besteht eine Verbindung zum Netz?",
        },
        _ => error.Message,
    };
}
