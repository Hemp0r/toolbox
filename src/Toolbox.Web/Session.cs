using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Führt Aktionen aus, schickt nach dem Ende der Sitzung zum Login und behält dabei die Entwürfe der Module.</summary>
public sealed class Session(IJSRuntime js, NavigationManager navigation, ModuleFrames frames)
{
    // Nur für diesen Tab und nur, bis er geschlossen wird.
    private const string SetupKey = "toolbox-einrichtung-spaeter";

    private bool _setupPostponed;

    /// <summary>Eine Meldung für Vorleser; ausgeben muss sie das Layout.</summary>
    public event Action<string>? Announced;

    public void Announce(string message) => Announced?.Invoke(message);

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
            return await SignInAgainAsync() ?? ex.Message;
        }
        catch (ToolboxException ex)
        {
            return ex.Message;
        }
        catch (JSException)
        {
            return T($"The browser did not allow this.");
        }
    }

    /// <summary>
    /// Der Nutzer meldet sich gerade ab oder hat es getan. Ein Modul, das noch arbeitet, bekommt dann 401 und führte ihn sonst gleich
    /// wieder zur Anmeldung, oft ganz ohne Rückfrage.
    /// </summary>
    public bool SigningOut { get; set; }

    /// <summary>Führt zur Anmeldung und danach zurück auf diese Seite. Entwürfe bleiben erhalten.</summary>
    /// <returns>Warum das nicht geht; null, wenn der Browser die Seite schon verlässt.</returns>
    public async Task<string?> SignInAgainAsync()
        => SigningOut ? T($"Signed out")
            : await SignInAsync() ? null : T($"Your sign-in has expired, and the text cannot be kept here while you sign in again. Sign in in a new tab and then save here.");

    /// <summary>"Später": bis zum Abmelden oder Schließen des Tabs führt die Startseite nicht zur Einrichtung.</summary>
    public async Task PostponeSetupAsync()
    {
        _setupPostponed = true;
        try
        {
            await js.InvokeVoidAsync("sessionStorage.setItem", SetupKey, "1");
        }
        catch (JSException)
        {
            // Dann gilt es bis zum Neuladen.
        }
    }

    public async Task<bool> IsSetupPostponedAsync()
    {
        try
        {
            return _setupPostponed
                || (_setupPostponed = await js.InvokeAsync<string?>("sessionStorage.getItem", SetupKey) is not null);
        }
        catch (JSException)
        {
            return false;
        }
    }

    /// <summary>Beim Abmelden, damit der Nächste an diesem Browser gefragt wird.</summary>
    public async Task ForgetPostponedSetupAsync()
    {
        _setupPostponed = false;
        try
        {
            await js.InvokeVoidAsync("sessionStorage.removeItem", SetupKey);
        }
        catch (JSException)
        {
            // Dann steht dort auch nichts.
        }
    }

    /// <returns>false, wenn ein Entwurf dabei verloren ginge; dann bleibt die Seite stehen.</returns>
    private async Task<bool> SignInAsync()
    {
        if (!await frames.HoldDraftsAsync())
            return false;

        var path = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        // Den Login gibt es nur auf dem Server, deshalb am Router vorbei.
        navigation.NavigateTo($"login?returnUrl={Uri.EscapeDataString(path)}", forceLoad: true);
        return true;
    }
}
