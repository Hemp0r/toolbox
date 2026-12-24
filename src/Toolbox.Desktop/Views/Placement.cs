using Avalonia;
using Avalonia.Controls;

namespace Toolbox.Desktop.Views;

/// <summary>
/// Setzt Fenster in die Ecke mit dem Symbol. Wo es genau sitzt, sagt kein System, aber überall rechts am Rand:
/// am Mac oben, unter Windows meist unten.
/// </summary>
internal static class Placement
{
    private const int Gap = 12;

    public static void KeepAtTray(Window window) => Keep(window, () => AtTray(window));

    /// <summary>Links neben dem offenen Fenster, unten bündig; ohne Fenster selbst in der Ecke.</summary>
    /// <param name="panel">Das Fenster; sein Rand ist durchsichtig und zählt nicht mit.</param>
    public static void KeepBeside(Window window, PanelWindow? panel) => Keep(window, () =>
    {
        if (panel is not { IsVisible: true })
            return AtTray(window);
        var size = PixelSize.FromSize(window.Bounds.Size, window.DesktopScaling);
        var edge = PixelRect.FromRect(panel.VisibleBounds, panel.DesktopScaling);
        return new PixelPoint(
            panel.Position.X + edge.X - size.Width - (int)(2 * Gap * panel.DesktopScaling),
            panel.Position.Y + edge.Bottom - size.Height);
    });

    private static void Keep(Window window, Func<PixelPoint?> position)
    {
        // Die Höhe hängt vom Inhalt ab und steht erst nach dem Layout fest.
        window.Opened += (_, _) => Move();
        window.SizeChanged += (_, _) => Move();

        void Move()
        {
            if (position() is { } point)
                window.Position = point;
        }
    }

    private static PixelPoint? AtTray(Window window)
    {
        if ((window.Screens.Primary ?? window.Screens.All.FirstOrDefault()) is not { } screen)
            return null;
        var visible = window is PanelWindow panel ? panel.VisibleBounds : new Rect(window.Bounds.Size);
        var edge = PixelRect.FromRect(visible, screen.Scaling);
        var gap = (int)(Gap * screen.Scaling);
        var area = screen.WorkingArea;
        // Fehlt oben ein Stück, ist dort eine Leiste und damit das Symbol.
        var top = area.Y > screen.Bounds.Y;
        return new PixelPoint(
            area.Right - gap - edge.Right,
            top ? area.Y + gap - edge.Y : area.Bottom - gap - edge.Bottom);
    }
}
