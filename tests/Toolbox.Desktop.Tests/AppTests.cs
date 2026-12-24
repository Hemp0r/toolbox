using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

public sealed class AppTests : UiTest
{
    [Fact]
    public Task Error_while_starting_is_shown_and_ends_the_app() => RunAsync(async _ =>
    {
        using var directory = new TempDirectory();
        using var instance = SingleInstance.TryClaim(directory.Path)!;
        var desktop = DispatchProxy.Create<IClassicDesktopStyleApplicationLifetime, Lifetime>();
        var lifetime = (Lifetime)desktop;
        var windows = new List<NoticeWindow>();
        using var opened = Window.WindowOpenedEvent.AddClassHandler<NoticeWindow>((window, _) => windows.Add(window));

        new App
        {
            Start = new AppStart(instance, directory.Path, AppCommand.Show),
            CreatePlatform = () => throw new InvalidOperationException("geheim"),
            ApplicationLifetime = desktop,
        }.OnFrameworkInitializationCompleted();
        await UntilAsync(() => windows.Count == 1);

        var texts = windows[0].GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Die Toolbox-App startet nicht", texts);
        Assert.Contains(texts, t => t?.Contains("InvalidOperationException") == true);
        Assert.DoesNotContain(texts, t => t?.Contains("geheim") == true);
        Assert.Null(lifetime.ExitCode);

        windows[0].Close();
        await UntilAsync(() => lifetime.ExitCode is not null);
        Assert.Equal(1, lifetime.ExitCode);
    });

    /// <summary>
    /// Merkt sich nur das Beenden; das echte hielte auch die anderen Tests an. Als Proxy, weil Avalonia
    /// eigene Klassen für diese Schnittstelle nicht zulässt.
    /// </summary>
    public class Lifetime : DispatchProxy
    {
        public int? ExitCode { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IClassicDesktopStyleApplicationLifetime.Shutdown))
                ExitCode = (int)args![0]!;
            return null;
        }
    }
}
