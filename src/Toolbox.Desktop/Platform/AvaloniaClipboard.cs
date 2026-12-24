using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace Toolbox.Desktop.Platform;

/// <summary>Die Zwischenablage des Systems. Avalonia gibt sie nur über ein Fenster her, auch ein unsichtbares.</summary>
/// <param name="changes">Siehe <see cref="ChangeCount"/>.</param>
public sealed class AvaloniaClipboard(TopLevel owner, Func<long?> changes) : Services.IClipboard
{
    private Avalonia.Input.Platform.IClipboard Clipboard
        => owner.Clipboard ?? throw new InvalidOperationException("Keine Zwischenablage.");

    public long? ChangeCount => changes();

    public async Task<string?> GetTextAsync()
        // Bei einer kopierten Datei liegt oft ihr Name als Text dabei, gemeint ist aber die Datei.
        => (await Clipboard.GetDataFormatsAsync()).Contains(DataFormat.File) ? null : await Clipboard.TryGetTextAsync();

    public async Task SetTextAsync(string text)
    {
        await Clipboard.SetTextAsync(text);
        // Unter Windows bleibt der Text so auch nach dem Beenden der App; anderswo tut es nichts.
        await Clipboard.FlushAsync();
    }
}
