using Avalonia.Input;

namespace Toolbox.Desktop.Services;

/// <summary>Eine Tastenkombination; als Text zum Beispiel "Ctrl+Alt+C".</summary>
public sealed record Hotkey(KeyModifiers Modifiers, Key Key)
{
    public static readonly Hotkey DefaultSend = new(KeyModifiers.Control | KeyModifiers.Alt, Key.C);
    public static readonly Hotkey DefaultLatest = new(KeyModifiers.Control | KeyModifiers.Alt, Key.V);

    // In der Reihenfolge, in der macOS sie anzeigt.
    private static readonly (KeyModifiers Modifier, string Name, string Mac)[] Names =
    [
        (KeyModifiers.Control, "Ctrl", "⌃"),
        (KeyModifiers.Alt, "Alt", "⌥"),
        (KeyModifiers.Shift, "Shift", "⇧"),
        (KeyModifiers.Meta, "Meta", "⌘"),
    ];

    /// <summary>
    /// Buchstabe, Ziffer oder F-Taste, und mehr als nur Umschalt dazu: sonst ließe sich das Zeichen in keiner
    /// App mehr tippen.
    /// </summary>
    public bool IsUsable => (Modifiers & ~KeyModifiers.Shift) != 0
        && Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F12;

    /// <returns>null, wenn der Text keine brauchbare Kombination ist.</returns>
    public static Hotkey? Parse(string? text)
    {
        if (text?.Split('+') is not [.. var modifiers, var key])
            return null;

        var hotkey = new Hotkey(KeyModifiers.None, Key.None);
        foreach (var name in modifiers)
        {
            var modifier = Names.FirstOrDefault(n => n.Name == name).Modifier;
            if (modifier == KeyModifiers.None)
                return null;
            hotkey = hotkey with { Modifiers = hotkey.Modifiers | modifier };
        }

        // Enum.TryParse nähme sonst auch Zahlen als Tastennummer.
        if (key is [>= '0' and <= '9'])
            key = $"D{key}";
        else if (key is not [>= 'A' and <= 'Z', ..])
            return null;
        hotkey = hotkey with { Key = Enum.TryParse<Key>(key, out var parsed) ? parsed : Key.None };
        return hotkey.IsUsable ? hotkey : null;
    }

    /// <summary>So, wie das System Tastenkombinationen schreibt.</summary>
    public string Display(bool mac) => mac
        ? string.Concat(ActiveModifiers.Select(n => n.Mac)) + KeyName
        : ToString();

    public override string ToString() => string.Join('+', [.. ActiveModifiers.Select(n => n.Name), KeyName]);

    private IEnumerable<(KeyModifiers Modifier, string Name, string Mac)> ActiveModifiers
        => Names.Where(n => Modifiers.HasFlag(n.Modifier));

    private string KeyName => Key is >= Key.D0 and <= Key.D9 ? Key.ToString()[1..] : Key.ToString();
}
