using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Ohne Schlüsselbund bleibt das Token nur im Arbeitsspeicher, nie in einer Datei.</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private string? _token;

    public string? Read() => _token;
    public void Write(string token) => _token = token;
    public void Delete() => _token = null;
}

public sealed class UnsupportedHotkeys : IHotkeys
{
    public bool Supported => false;
    public event Action<HotkeyAction> Pressed { add { } remove { } }

    public bool TryRegister(HotkeyAction action, Hotkey key, out string? error)
    {
        error = "Auf diesem System gibt es keine Tastenkombinationen für die App.";
        return false;
    }

    public void Clear() { }
    public void Dispose() { }
}

public sealed class UnsupportedAutostart : IAutostart
{
    public bool Supported => false;

    public bool Enabled
    {
        get => false;
        set => throw new IOException("Auf diesem System kann die App nicht von selbst starten.");
    }
}
