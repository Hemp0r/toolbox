using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Toolbox.Desktop.Platform;

/// <summary>Das Symbol in der Menüleiste oder im Infobereich; Dispose entfernt es.</summary>
public interface ITray : IDisposable
{
    /// <summary>Wo es sitzt, in den Koordinaten der Fenster; null, wenn das System es nicht sagt.</summary>
    PixelRect? Area { get; }
}

/// <summary>Zeile im Menü des Symbols.</summary>
public sealed record TrayEntry(string Text, Action Run);

/// <param name="clicked">Der gewöhnliche Klick; die rechte Taste öffnet das Menü.</param>
/// <param name="menu">null ist eine Trennlinie.</param>
public delegate ITray ShowTray(Action clicked, IReadOnlyList<TrayEntry?> menu);

/// <summary>Unter Windows und Linux meldet Avalonias Symbol den Klick, aber nicht, wo es sitzt.</summary>
public sealed class AvaloniaTray : ITray
{
    private readonly TrayIcon _icon;

    private AvaloniaTray(Action clicked, IReadOnlyList<TrayEntry?> entries)
    {
        var menu = new NativeMenu();
        foreach (var entry in entries)
        {
            var item = entry is null ? new NativeMenuItemSeparator() : new NativeMenuItem(entry.Text);
            if (entry is not null)
                item.Click += (_, _) => entry.Run();
            menu.Add(item);
        }
        _icon = new TrayIcon
        {
            ToolTipText = "Toolbox",
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://toolbox-desktop/Assets/icon.png"))),
            Menu = menu,
        };
        _icon.Clicked += (_, _) => clicked();
        TrayIcon.SetIcons(Application.Current!, [_icon]);
    }

    public static ITray Show(Action clicked, IReadOnlyList<TrayEntry?> menu) => new AvaloniaTray(clicked, menu);

    public PixelRect? Area => null;

    public void Dispose() => _icon.Dispose();
}
