using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Unter Linux: dort gibt es keinen Weg, der auf jeder Oberfläche geht.</summary>
public sealed class UnsupportedHotkeys : IHotkeys
{
    public bool Supported => false;
    public event Action<HotkeyAction> Pressed { add { } remove { } }

    public bool TryRegister(HotkeyAction action, Hotkey key, out string? error)
    {
        error = T($"There are no shortcuts for the app on this system.");
        return false;
    }

    public void Clear() { }
    public void Dispose() { }
}
