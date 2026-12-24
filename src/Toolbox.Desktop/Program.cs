using Avalonia;
using Avalonia.Controls;
using Toolbox.Desktop;
using Toolbox.Desktop.Services;

internal static class Program
{
    private static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(5);

    [STAThread]
    private static int Main(string[] args)
    {
        if (SingleInstance.ParseArguments(args) is not { } command)
        {
            Console.Error.WriteLine("Aufruf: toolbox-desktop [send | latest]");
            return 2;
        }

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "Toolbox");
        using var instance = SingleInstance.TryClaim(directory);
        if (instance is null)
        {
            if (SingleInstance.TrySendAsync(directory, command, HandOverTimeout).GetAwaiter().GetResult())
                return 0;
            Console.Error.WriteLine("Die laufende Toolbox-App antwortet nicht.");
            return 1;
        }

        return AppBuilder.Configure(() => new App { Start = new AppStart(instance, directory, command) })
            .UsePlatformDetect()
            // Nur in der Menüleiste, nicht im Dock.
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
