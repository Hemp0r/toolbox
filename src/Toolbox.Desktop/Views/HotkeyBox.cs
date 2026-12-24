using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Views;

/// <summary>Ein Feld, das die gedrückte Tastenkombination übernimmt, statt zu tippen.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly StyledProperty<Hotkey?> HotkeyProperty =
        AvaloniaProperty.Register<HotkeyBox, Hotkey?>(nameof(Hotkey));

    public HotkeyBox()
    {
        IsReadOnly = true;
        MinWidth = 104;
        FontSize = 17;
        LetterSpacing = 2;
        TextAlignment = TextAlignment.Center;
    }

    /// <summary>Jede gedrückte Kombination, auch eine, die das Feld nicht übernimmt.</summary>
    public event Action<Hotkey>? Pressed;

    public Hotkey? Hotkey
    {
        get => GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HotkeyProperty)
            Text = Hotkey is { } key ? Shortcuts.Display(key) : "";
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var pressed = new Hotkey(e.KeyModifiers, e.Key);
        if (!pressed.IsCombination)
        {
            // Tab und Enter sollen weiter funktionieren.
            base.OnKeyDown(e);
            return;
        }
        if (pressed.IsUsable)
            Hotkey = pressed;
        Pressed?.Invoke(pressed);
        e.Handled = true;
    }
}
