using Avalonia;
using Avalonia.Controls;

namespace Toolbox.Desktop.Views;

/// <summary>
/// Setzt Fenster ans Symbol. Wo es genau sitzt, sagt nur der Mac. Sonst ist es überall rechts am Rand, unter
/// Windows meist unten.
/// </summary>
public static class Placement
{
    private const int Gap = 12;

    public static void KeepAtTray(Window window, Func<PixelRect?> icon) => Keep(window, () => AtTray(window, icon()));

    /// <summary>Links neben dem offenen Fenster, unten bündig; ohne Fenster selbst in der Ecke.</summary>
    /// <param name="panel">Das Fenster; sein Rand ist durchsichtig und zählt nicht mit.</param>
    public static void KeepBeside(Window window, PanelWindow? panel, Func<PixelRect?> icon) => Keep(window, () =>
    {
        if (panel is not { IsVisible: true })
            return AtTray(window, icon());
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

    private static PixelPoint? AtTray(Window window, PixelRect? icon)
    {
        // Ein Symbol, für das kein Platz ist, liegt manchmal außerhalb jedes Bildschirms.
        var iconScreen = icon is { } area ? window.Screens.ScreenFromPoint(area.Center) : null;
        if ((iconScreen ?? window.Screens.Primary ?? window.Screens.All.FirstOrDefault()) is not { } screen)
            return null;
        var visible = window is PanelWindow panel ? panel.VisibleBounds : new Rect(window.Bounds.Size);
        return At(iconScreen is null ? null : icon, screen.Bounds, screen.WorkingArea,
            PixelRect.FromRect(visible, screen.Scaling), (int)(Gap * screen.Scaling));
    }

    /// <summary>Mittig am Symbol, aber ganz auf dem Bildschirm; ohne Symbol in der Ecke.</summary>
    /// <param name="visible">Der sichtbare Teil des Fensters, von dessen Ecke aus.</param>
    public static PixelPoint At(PixelRect? icon, PixelRect screen, PixelRect working, PixelRect visible, int gap)
    {
        var right = working.Right - gap - visible.Width;
        var left = icon is { } area ? Math.Clamp(area.Center.X - visible.Width / 2, Math.Min(working.X + gap, right), right) : right;
        // Fehlt oben ein Stück, ist dort eine Leiste und damit das Symbol.
        var top = icon is { } at ? at.Center.Y < screen.Center.Y : working.Y > screen.Y;
        return new PixelPoint(
            left - visible.X,
            (top ? Math.Max(working.Y, icon?.Bottom ?? working.Y) + gap : working.Bottom - gap - visible.Height) - visible.Y);
    }
}
