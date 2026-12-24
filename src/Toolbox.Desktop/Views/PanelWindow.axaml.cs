using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Toolbox.Desktop.ViewModels;

namespace Toolbox.Desktop.Views;

/// <summary>Das Fenster am Symbol. Es schließt sich, sobald man woanders hinklickt, und mit Escape.</summary>
public sealed partial class PanelWindow : Window
{
    private bool _closing;

    public PanelWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => CloseOnce();
        Closing += (_, _) => _closing = true;
    }

    public event Action? WebsiteRequested;
    public event Action? SettingsRequested;
    public event Action? ReconnectRequested;

    /// <summary>
    /// Schließt mit Escape zuerst einen Hinweis; false, wenn keiner darauf wartet. Der Hinweis selbst bekommt keine
    /// Tasten, denn er nimmt niemandem den Fokus weg.
    /// </summary>
    public Func<bool> DismissNotice { get; set; } = () => false;

    /// <summary>Ohne den durchsichtigen Rand.</summary>
    public Rect VisibleBounds => Card.Bounds;

    private PanelViewModel Model => (PanelViewModel)DataContext!;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e is { Handled: false, Key: Key.Escape } && !DismissNotice())
            CloseOnce();
    }

    // Beim Schließen verliert das Fenster auch den Fokus.
    private void CloseOnce()
    {
        if (!_closing)
            Close();
    }

    private void OnSend(object? sender, RoutedEventArgs e) => _ = Model.SendAsync();

    private void OnLatest(object? sender, RoutedEventArgs e) => _ = Model.FetchLatestAsync();

    private void OnItem(object? sender, RoutedEventArgs e)
        => _ = Model.CopyAsync((SnippetItem)((Control)sender!).DataContext!);

    private void OnWebsite(object? sender, RoutedEventArgs e) => WebsiteRequested?.Invoke();

    private void OnReconnect(object? sender, RoutedEventArgs e) => ReconnectRequested?.Invoke();

    private void OnSettings(object? sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
}
