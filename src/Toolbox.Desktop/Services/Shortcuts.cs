namespace Toolbox.Desktop.Services;

/// <summary>Meldet die eingestellten Tastenkürzel an und weiß, welche davon wirken.</summary>
public sealed class Shortcuts(IHotkeys hotkeys)
{
    /// <summary>So, wie man es anzeigt; null, wenn es nicht wirkt.</summary>
    public string? Send { get; private set; }

    /// <inheritdoc cref="Send"/>
    public string? Latest { get; private set; }

    public static string Display(Hotkey key) => key.Display(OperatingSystem.IsMacOS());

    /// <returns>Was nicht ging, zum Anzeigen; null, wenn alles wirkt oder das System keine Tastenkürzel kennt.</returns>
    public string? Register(Settings settings)
    {
        Clear();
        if (!hotkeys.Supported)
            return null;

        var errors = new List<string>();
        Send = Register(HotkeyAction.Send, settings.Send);
        Latest = Register(HotkeyAction.Latest, settings.Latest);
        return errors.Count == 0 ? null : string.Join('\n', errors);

        string? Register(HotkeyAction action, Hotkey key)
        {
            var text = Display(key);
            if (hotkeys.TryRegister(action, key, out var error))
                return text;
            errors.Add($"{text}: {error}");
            return null;
        }
    }

    public void Clear()
    {
        hotkeys.Clear();
        Send = Latest = null;
    }
}
