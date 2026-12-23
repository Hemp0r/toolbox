using Microsoft.JSInterop;

namespace Toolbox.Web;

/// <summary>Der Text für die Zwischenablage. wwwroot/clipboard.js holt ihn erst, wenn der Browser gefragt ist.</summary>
public sealed class ClipboardSource(Func<Task<string>> read)
{
    private Task<string>? _text;

    /// <summary>Warum der Text nicht zu bekommen war; auf dem Weg über JavaScript geht der Grund verloren.</summary>
    public Exception? Error => _text?.Exception?.InnerException;

    [JSInvokable]
    public Task<string> ReadAsync() => _text = read();
}
