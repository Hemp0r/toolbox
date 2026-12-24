using Avalonia;
using Avalonia.Controls;
using Toolbox.Desktop;
using Toolbox.Desktop.Platform;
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
        SingleInstance? instance;
        try
        {
            instance = SingleInstance.TryClaim(directory);
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Der Ordner der App ist nicht benutzbar: {ex.Message}");
            return Run(null, () => new App { Failure = $"Der Ordner „{directory}“ ist nicht benutzbar." });
        }

        using (instance)
        {
            if (instance is not null)
                return Run(instance, () => new App { Start = new AppStart(instance, directory, command) });
        }

        var answer = SingleInstance.TrySendAsync(directory, command, HandOverTimeout).GetAwaiter().GetResult();
        if (answer == HandOver.Accepted)
            return 0;
        Console.Error.WriteLine(answer == HandOver.NoDisplay
            ? "Der Bildschirm ist aus. Die Toolbox-App startet erst, wenn er an ist; versuche es dann noch einmal."
            : "Die laufende Toolbox-App antwortet nicht.");
        return 1;
    }

    private static int Run(SingleInstance? instance, Func<App> app)
    {
        DisplayWait.UntilActive(instance, PlatformServices.HasDisplay, PlatformServices.WaitForDisplay);
        return AppBuilder.Configure(app)
            .UsePlatformDetect()
            // Nur in der Menüleiste, nicht im Dock.
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
