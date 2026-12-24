using Microsoft.JSInterop;

namespace Toolbox.Web;

/// <summary>Tab, Fokus und Scrollposition, siehe wwwroot/page.js. Geht etwas davon nicht, läuft die Seite weiter.</summary>
public sealed class BrowserPage(IJSRuntime js)
{
    /// <summary>Ruft "ReloadAsync" auf, sobald der Tab wieder zu sehen ist.</summary>
    public Task WatchAsync<T>(DotNetObjectReference<T> page) where T : class => CallAsync("toolbox.watch", page);

    public Task UnwatchAsync() => CallAsync("toolbox.unwatch");

    /// <summary>Merkt sich Fokus und Scrollposition für <see cref="RestoreAsync"/>.</summary>
    /// <returns>Die id der Zeile mit dem Fokus; null, wenn er woanders steht.</returns>
    public async Task<string?> HoldAsync()
    {
        try
        {
            return await js.InvokeAsync<string?>("toolbox.hold");
        }
        catch (JSException)
        {
            return null;
        }
    }

    public Task RestoreAsync() => CallAsync("toolbox.restore");

    private async Task CallAsync(string function, params object?[] args)
    {
        try
        {
            await js.InvokeVoidAsync(function, args);
        }
        catch (JSException)
        {
            // Siehe oben.
        }
    }
}
