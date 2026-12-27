namespace Toolbox.Abstractions;

/// <summary>Was ein Modul den Kern fragen muss, wenn es Einträge ohne Anmeldung erreichbar macht.</summary>
public interface IPublicAccess
{
    /// <summary>Darunter liegen die öffentlichen Wege, etwa "https://link.example.com", ohne "/" am Ende; null, wenn es keine gibt.</summary>
    string? Address { get; }

    /// <summary>Aufrufen, bevor ein Eintrag öffentlich wird.</summary>
    /// <exception cref="RejectedException">
    /// 403, wenn die Anfrage nicht aus einer Browser-Sitzung kommt; 409, wenn es keine öffentliche Adresse gibt.
    /// </exception>
    void RequireAllowed();

    /// <summary>
    /// Bei jedem öffentlichen Aufruf für den Besitzer des Eintrags fragen: Ist er gesperrt, gibt es den Eintrag nicht.
    /// Im eigenen Prozess geht das nur in einer öffentlichen Route.
    /// </summary>
    Task<bool> IsActiveAsync(Guid userId, CancellationToken ct);
}
