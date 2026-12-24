using Avalonia.Controls;
using Avalonia.Interactivity;
using Toolbox.Desktop.ViewModels;

namespace Toolbox.Desktop.Views;

public sealed partial class SetupWindow : Window
{
    private const double PreferredHeight = 660;
    private const double TitleBarHeight = 40;

    private readonly CancellationTokenSource _closed;

    public SetupWindow() : this(CancellationToken.None)
    {
    }

    public SetupWindow(CancellationToken stopping)
    {
        InitializeComponent();
        SendKey.Pressed += key => Model.CheckHotkey(key);
        LatestKey.Pressed += key => Model.CheckHotkey(key);
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen)
            FitTo(screen.WorkingArea.Height / screen.Scaling - TitleBarHeight);
        // Wer das Fenster schließt, will auch nicht mehr verbinden.
        _closed = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        Closed += (_, _) => _closed.Cancel();
        Opened += (_, _) => (string.IsNullOrEmpty(Address.Text) ? Address : Token).Focus();
    }

    public event Action? Connected;

    private SetupViewModel Model => (SetupViewModel)DataContext!;

    /// <summary>Höchstens so hoch; was nicht hineinpasst, lässt sich scrollen, der Knopf bleibt sichtbar.</summary>
    public void FitTo(double availableHeight)
        => (Page.MinHeight, Page.MaxHeight) = (Math.Min(PreferredHeight, availableHeight), availableHeight);

    private async void OnConnect(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await Model.ConnectAsync(_closed.Token))
                Connected?.Invoke();
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // Das Fenster ist schon zu.
        }
    }
}
