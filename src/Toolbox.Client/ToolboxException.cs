namespace Toolbox.Client;

public enum ToolboxError
{
    /// <summary>Keine Sitzung, oder das Token ist unbekannt oder abgelaufen.</summary>
    NotSignedIn,
    Forbidden,
    NotFound,

    /// <summary>Die Toolbox nimmt die Eingabe nicht an; die Meldung sagt, warum.</summary>
    Rejected,
    TooManyRequests,

    /// <summary>Kein Netz, keine Antwort in der erlaubten Zeit, oder nur ein Proxy antwortet.</summary>
    Unreachable,

    /// <summary>Es kam eine Antwort, aber keine, die zur API passt.</summary>
    Unexpected,
}

/// <summary>Die Meldung ist zum Anzeigen gedacht und enthält weder Inhalte noch Tokens.</summary>
public sealed class ToolboxException(ToolboxError error, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public ToolboxError Error { get; } = error;
}
