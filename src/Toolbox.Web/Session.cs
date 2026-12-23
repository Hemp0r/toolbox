using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Führt Aktionen aus, schickt nach dem Ende der Sitzung zum Login und behält dabei den Entwurf.</summary>
public sealed class Session(IJSRuntime js, NavigationManager navigation)
{
    // Nur für diesen Tab und nur, bis er geschlossen wird.
    private const string DraftKey = "toolbox-entwurf";

    /// <summary>Der noch nicht gespeicherte Text. Hier statt auf der Seite, damit er einen Seitenwechsel übersteht.</summary>
    public string Draft { get; set; } = "";

    /// <returns>Die Meldung zum Anzeigen; null, wenn es geklappt hat.</returns>
    public async Task<string?> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (ToolboxException ex) when (ex.Error == ToolboxError.NotSignedIn)
        {
            return await SignInAsync() ? ex.Message : "Die Anmeldung ist abgelaufen, und der Text ist zu groß, "
                + "um ihn dabei zu behalten. Melde dich in einem neuen Tab an und speichere dann hier.";
        }
        catch (ToolboxException ex)
        {
            return ex.Message;
        }
        catch (JSException)
        {
            return "Der Browser hat das nicht erlaubt.";
        }
    }

    /// <summary>Holt den Entwurf nach dem Login zurück.</summary>
    public async Task RestoreDraftAsync()
    {
        try
        {
            if (await js.InvokeAsync<string?>("sessionStorage.getItem", DraftKey) is not { } draft)
                return;
            if (Draft.Length == 0)
                Draft = draft;
            await js.InvokeVoidAsync("sessionStorage.removeItem", DraftKey);
        }
        catch (JSException)
        {
            // Der Browser verbietet das Speichern, dann gibt es auch keinen Entwurf.
        }
    }

    public async Task ClearDraftAsync()
    {
        Draft = "";
        try
        {
            await js.InvokeVoidAsync("sessionStorage.removeItem", DraftKey);
        }
        catch (JSException)
        {
            // Wie oben.
        }
    }

    /// <returns>false, wenn der Entwurf dabei verloren ginge; dann bleibt die Seite stehen.</returns>
    private async Task<bool> SignInAsync()
    {
        try
        {
            if (Draft.Length > 0)
                await js.InvokeVoidAsync("sessionStorage.setItem", DraftKey, Draft);
        }
        catch (JSException)
        {
            return false;
        }

        var path = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        // Den Login gibt es nur auf dem Server, deshalb am Router vorbei.
        navigation.NavigateTo($"login?returnUrl={Uri.EscapeDataString(path)}", forceLoad: true);
        return true;
    }
}
