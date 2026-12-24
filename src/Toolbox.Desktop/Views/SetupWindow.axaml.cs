using Avalonia.Controls;
using Avalonia.Input;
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
        Opened += (_, _) => (string.IsNullOrEmpty(Address.Text) ? Address : Model.TokenFirst ? Token : (Control)SignIn).Focus();
    }

    public event Action? Connected;

    /// <summary>Das Verbinden ging nach dem Schließen weiter und scheiterte; mit der Meldung zum Anzeigen.</summary>
    public event Action<string>? FailedAfterClosing;

    /// <summary>Schließt mit Escape zuerst einen Hinweis; false, wenn keiner darauf wartet.</summary>
    public Func<bool> DismissNotice { get; set; } = () => false;

    private SetupViewModel Model => (SetupViewModel)DataContext!;

    /// <summary>Höchstens so hoch; was nicht hineinpasst, lässt sich scrollen, der Knopf bleibt sichtbar.</summary>
    public void FitTo(double availableHeight)
        => (Page.MinHeight, Page.MaxHeight) = (Math.Min(PreferredHeight, availableHeight), availableHeight);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Solange die App wartet, bricht Escape das ab.
        if (e is { Handled: false, Key: Key.Escape } && !Model.IsWaiting)
            e.Handled = DismissNotice();
    }

    private void OnConnect(object? sender, RoutedEventArgs e) => _ = RunAsync(Model.ConnectAsync);

    private async void OnSignIn(object? sender, RoutedEventArgs e)
    {
        var done = RunAsync(Model.SignInAsync);
        // Der eben gedrückte Knopf ist jetzt gesperrt und hat den Fokus verloren.
        if (Model.IsWaiting)
            Cancel.Focus();
        await done;
        if (!_closed.IsCancellationRequested)
            SignIn.Focus();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Model.CancelSignIn();

    private async Task RunAsync(Func<CancellationToken, Task<bool>> connect)
    {
        try
        {
            if (await connect(_closed.Token))
                Connected?.Invoke();
            else if (_closed.IsCancellationRequested && Model.Error is { } error)
                FailedAfterClosing?.Invoke(error);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // Das Fenster ist schon zu.
        }
    }
}
