namespace Toolbox.Desktop.Services;

/// <summary>Der Schlüsselbund des Betriebssystems. Ein Fehler ist eine <see cref="SecretStoreException"/>.</summary>
public interface ISecretStore
{
    /// <returns>null, wenn keines gespeichert ist.</returns>
    string? Read();
    void Write(string token);
    void Delete();
}

/// <summary>Die Meldung ist zum Anzeigen gedacht und enthält kein Token.</summary>
public sealed class SecretStoreException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Tastenkürzel, die auch wirken, wenn eine andere App vorn ist.</summary>
public interface IHotkeys : IDisposable
{
    bool Supported { get; }

    /// <param name="error">Der Grund zum Anzeigen, zum Beispiel dass eine andere App es schon benutzt.</param>
    bool TryRegister(HotkeyAction action, Hotkey key, out string? error);
    void Clear();

    /// <summary>Darf auf jedem Thread kommen.</summary>
    event Action<HotkeyAction> Pressed;
}

/// <summary>Start beim Anmelden am Rechner. Klappt das Ändern nicht, ist das eine <see cref="IOException"/>.</summary>
public interface IAutostart
{
    bool Supported { get; }
    bool Enabled { get; set; }
}

public interface IClipboard
{
    /// <returns>null, wenn etwas anderes als Text darin liegt oder gar nichts.</returns>
    Task<string?> GetTextAsync();
    Task SetTextAsync(string text);
}

public enum HotkeyAction { Send, Latest }

/// <param name="IsError">Die Aktion hat nicht getan, was sie sollte.</param>
public sealed record Notice(string Title, string? Detail, bool IsError);
