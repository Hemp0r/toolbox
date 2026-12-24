using Toolbox.Desktop.Platform.Linux;
using Toolbox.Desktop.Platform.Mac;
using Toolbox.Desktop.Platform.Windows;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Was jedes Betriebssystem anders macht.</summary>
public sealed record PlatformServices(ISecretStore Secrets, IHotkeys Hotkeys, IAutostart Autostart)
{
    // Als Paket sagt die Info.plist, wie die App heißt.
    private const string DefaultName = "toolbox-desktop";

    /// <summary>Siehe <see cref="IClipboard.ChangeCount"/>.</summary>
    public Func<long?> ClipboardChanges { get; init; } = () => null;

    public ShowTray ShowTray { get; init; } = AvaloniaTray.Show;

    /// <summary>Ob es einen Bildschirm gibt, mit dem Avalonia starten kann.</summary>
    public static bool HasDisplay() => !OperatingSystem.IsMacOS() || MacDisplay.IsActive();

    /// <summary>Die Pause zwischen zwei Fragen nach <see cref="HasDisplay"/>. Nur vom Haupt-Thread aus.</summary>
    public static void WaitForDisplay()
    {
        var time = TimeSpan.FromSeconds(1);
        if (OperatingSystem.IsMacOS())
            MacDisplay.Pause(time);
        else
            Thread.Sleep(time);
    }

    /// <summary>Wählt nach Betriebssystem aus.</summary>
    public static PlatformServices Create()
    {
        var program = Environment.ProcessPath!;
        // Mac: ~/Library/Application Support; Linux: ~/.config.
        var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows())
            return new PlatformServices(
                new WindowsCredentials(DefaultName), new WindowsHotkeys(), new WindowsAutostart(program))
            {
                ClipboardChanges = WindowsClipboard.Changes,
            };
        if (OperatingSystem.IsMacOS())
        {
            var name = CoreFoundation.BundleIdentifier() ?? DefaultName;
            return new PlatformServices(
                new MacKeychain(name), new MacHotkeys(MacKeyboard.CodeOf), new FileAutostart(
                    Path.Combine(Path.GetDirectoryName(data)!, "LaunchAgents", $"{name}.plist"),
                    LaunchAgent.Content(name, program)))
            {
                ClipboardChanges = MacClipboard.Changes,
                ShowTray = MacTray.Show,
            };
        }
        return new PlatformServices(
            new SecretTool(DefaultName), new UnsupportedHotkeys(), new FileAutostart(
                Path.Combine(data, "autostart", $"{DefaultName}.desktop"), DesktopEntry.Content(program)));
    }
}
