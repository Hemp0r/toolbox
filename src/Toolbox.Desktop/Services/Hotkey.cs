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

    /// <summary>Was das System oder fast jede App mit zwei Zusatztasten oder einer F-Taste schon benutzt.</summary>
    private static readonly HashSet<Hotkey> Reserved =
    [
        new(KeyModifiers.Alt, Key.F4),
        new(KeyModifiers.Control, Key.F4),
        // Mac: Bildschirmfotos, Wiederholen, Abmelden, Sperren.
        new(KeyModifiers.Shift | KeyModifiers.Meta, Key.D3),
        new(KeyModifiers.Shift | KeyModifiers.Meta, Key.D4),
        new(KeyModifiers.Shift | KeyModifiers.Meta, Key.D5),
        new(KeyModifiers.Shift | KeyModifiers.Meta, Key.Z),
        new(KeyModifiers.Shift | KeyModifiers.Meta, Key.Q),
        new(KeyModifiers.Control | KeyModifiers.Meta, Key.Q),
        // Windows und Linux: Wiederholen, Kopieren und Einfügen im Terminal.
        new(KeyModifiers.Control | KeyModifiers.Shift, Key.Z),
        new(KeyModifiers.Control | KeyModifiers.Shift, Key.C),
        new(KeyModifiers.Control | KeyModifiers.Shift, Key.V),
    ];

    /// <summary>Buchstabe, Ziffer oder F-Taste mit mehr als nur Umschalt; Umschalt allein ist normales Tippen.</summary>
    public bool IsCombination => (Modifiers & ~KeyModifiers.Shift) != 0 && (IsCharacter || IsFunctionKey);

    /// <summary>
    /// Buchstaben und Ziffern brauchen zwei Zusatztasten: mit einer sind sie überall vergeben (Cmd+C, Ctrl+V)
    /// oder tippen am Mac ein Sonderzeichen (Alt).
    /// </summary>
    public bool IsUsable => IsUsableOn(OperatingSystem.IsWindows());

    public bool IsUsableOn(bool windows) => IsCombination
        && (IsFunctionKey || ActiveModifiers.Count() >= 2 && !TypesCharacter(windows))
        && !Reserved.Contains(this)
        // Die Windows-Taste behält sich das System vor, F12 der Debugger.
        && !(windows && (Key == Key.F12 || Modifiers.HasFlag(KeyModifiers.Meta)));

    // Alt+Umschalt tippt am Mac ein Sonderzeichen. Unter Windows ist Ctrl+Alt dasselbe wie AltGr; welche Tasten
    // damit tippen, hängt von der Tastatur ab. Nur die beiden Vorschläge bleiben, auf der deutschen sind sie frei.
    private bool TypesCharacter(bool windows) => (Modifiers & ~KeyModifiers.Shift) switch
    {
        KeyModifiers.Alt => true,
        KeyModifiers.Control | KeyModifiers.Alt => windows && this != DefaultSend && this != DefaultLatest,
        _ => false,
    };

    private bool IsCharacter => Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9;

    private bool IsFunctionKey => Key is >= Key.F1 and <= Key.F12;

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
