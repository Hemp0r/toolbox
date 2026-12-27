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
        SystemLanguages.Use();
        if (SingleInstance.ParseArguments(args) is not { } command)
        {
            Console.Error.WriteLine(T($"Usage: toolbox-desktop [send | latest]"));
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
            Console.Error.WriteLine(T($"The folder of the app cannot be used: {ex.Message}"));
            return Run(null, command, _ => new App { Failure = T($"The folder “{directory}” cannot be used.") });
        }

        using (instance)
        {
            if (instance is not null)
                return Run(instance, command, first => new App { Start = new AppStart(instance, directory, first) });
        }

        var answer = SingleInstance.TrySendAsync(directory, command, HandOverTimeout).GetAwaiter().GetResult();
        if (answer == HandOver.Accepted)
            return 0;
        Console.Error.WriteLine(answer == HandOver.NoDisplay
            ? T($"The screen is off. The Toolbox app only starts when it is on; try again then.")
            : T($"The running Toolbox app does not answer."));
        return 1;
    }

    private static int Run(SingleInstance? instance, AppCommand command, Func<AppCommand, App> app)
    {
        var first = DisplayWait.UntilActive(
            instance, command, PlatformServices.HasDisplay, PlatformServices.WaitForDisplay);
        if (first != command)
            Console.Error.WriteLine(T($"The screen was off. The Toolbox app has started now; run the command again."));
        return AppBuilder.Configure(() => app(first))
            .UsePlatformDetect()
            // Nur in der Menüleiste, nicht im Dock.
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
