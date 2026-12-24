namespace Toolbox.Abstractions;

/// <summary>
/// Eine Ablehnung, deren Text der Nutzer sehen soll. Der Kern macht daraus bei Routen Problem Details
/// und bei MCP-Werkzeugen einen lesbaren Fehler.
/// </summary>
/// <param name="status">Der HTTP-Status der Route.</param>
/// <param name="field">Das betroffene Feld der Eingabe, falls es genau eines ist.</param>
public sealed class RejectedException(string message, int status = 400, string? field = null) : Exception(message)
{
    public int Status { get; } = status;

    public string? Field { get; } = field;

    public static RejectedException NotFound() => new("Das gibt es nicht oder nicht mehr.", 404);
}
