namespace Toolbox.Desktop.Services;

/// <summary>Der Schlüsselbund des Betriebssystems. Ein Fehler ist eine <see cref="SecretStoreException"/>.</summary>
public interface ISecretStore
{
    /// <returns>null, wenn keines gespeichert ist.</returns>
    string? Read();

    /// <summary>
    /// Stellt fest, ob sich etwas aufbewahren lässt, ohne den vorhandenen Eintrag anzufassen. Kann den Nutzer fragen und lange dauern.
    /// </summary>
    void Check();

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
    /// <summary>Steigt mit jeder Änderung, auch durch andere Apps; null, wenn das System nicht mitzählt.</summary>
    long? ChangeCount { get; }

    /// <returns>null, wenn etwas anderes als Text darin liegt oder gar nichts.</returns>
    Task<string?> GetTextAsync();
    Task SetTextAsync(string text);
}

public interface IBrowser
{
    /// <returns>false, wenn er sich nicht öffnen ließ.</returns>
    Task<bool> OpenAsync(Uri address);
}

public enum HotkeyAction { Send, Latest }

/// <param name="IsError">Die Aktion hat nicht getan, was sie sollte.</param>
/// <param name="NeedsSignIn">Die Toolbox nimmt das Token nicht mehr an; es hilft nur, neu zu verbinden.</param>
/// <param name="Stays">Bleibt stehen, bis der Nutzer ihn schließt.</param>
/// <param name="IsSignIn">Das Ergebnis einer Anmeldung. Das nächste ersetzt es.</param>
/// <param name="Remains">Was der Nutzer auch dann noch wissen muss, wenn das nächste Ergebnis dieses ersetzt.</param>
public sealed record Notice(
    string Title, string? Detail, bool IsError, bool NeedsSignIn = false, bool Stays = false, bool IsSignIn = false,
    Notice? Remains = null);
