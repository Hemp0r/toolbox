using Avalonia.Controls;
using Avalonia.Interactivity;
using Toolbox.Desktop.ViewModels;

namespace Toolbox.Desktop.Views;

public sealed partial class SetupWindow : Window
{
    private readonly CancellationTokenSource _closed;

    public SetupWindow() : this(CancellationToken.None)
    {
    }

    public SetupWindow(CancellationToken stopping)
    {
        InitializeComponent();
        // Wer das Fenster schließt, will auch nicht mehr verbinden.
        _closed = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        Closed += (_, _) => _closed.Cancel();
        Opened += (_, _) => (string.IsNullOrEmpty(Address.Text) ? Address : Token).Focus();
    }

    public event Action? Connected;

    private async void OnConnect(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await ((SetupViewModel)DataContext!).ConnectAsync(_closed.Token))
                Connected?.Invoke();
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // Das Fenster ist schon zu.
        }
    }
}
