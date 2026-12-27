using Toolbox.Texts;

namespace Toolbox.Abstractions;

/// <summary>
/// Eine Ablehnung, deren Text der Nutzer sehen soll. Der Kern macht daraus bei Routen Problem Details
/// und bei MCP-Werkzeugen einen lesbaren Fehler.
/// </summary>
/// <param name="status">Der HTTP-Status der Route.</param>
/// <param name="field">Das betroffene Feld der Eingabe, falls es genau eines ist.</param>
public sealed class RejectedException(Text explanation, int status = 400, string? field = null) : Exception, IExplained
{
    /// <param name="message">Schon in der Sprache dessen, der fragt.</param>
    public RejectedException(string message, int status = 400, string? field = null) : this(Text.Verbatim(message), status, field)
    {
    }

    public Text Explanation => explanation;

    public override string Message => explanation.ToString();

    public int Status { get; } = status;

    public string? Field { get; } = field;

    public static RejectedException NotFound() => new(T($"This does not exist, or no longer exists."), 404);
}
