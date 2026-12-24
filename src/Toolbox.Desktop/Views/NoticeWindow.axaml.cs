using Avalonia.Controls;
using Avalonia.Threading;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Views;

/// <summary>Ein Hinweis, der den Fokus nicht nimmt. Er verschwindet von selbst, außer er soll bleiben.</summary>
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
            if (DataContext is Notice { Stays: true })
                return;
            // Eine Fehlermeldung ist länger und will verstanden werden.
            _timer.Interval = TimeSpan.FromSeconds(DataContext is Notice { IsError: true } ? 8 : 4);
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
        Dismiss.Click += (_, _) => Close();
        Reconnect.Click += (_, _) => ReconnectRequested?.Invoke();
    }
}
