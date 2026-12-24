using Avalonia.Controls;
using Avalonia.Threading;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Views;

/// <summary>Ein Hinweis, der von selbst verschwindet und den Fokus nicht nimmt.</summary>
public sealed partial class NoticeWindow : Window
{
    private readonly DispatcherTimer _timer = new();

    public event Action? ReconnectRequested;

    public NoticeWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Close();
        Opened += (_, _) =>
        {
            // Eine Fehlermeldung ist länger und will verstanden werden.
            _timer.Interval = TimeSpan.FromSeconds(DataContext is Notice { IsError: true } ? 8 : 4);
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
        Reconnect.Click += (_, _) => ReconnectRequested?.Invoke();
    }
}
