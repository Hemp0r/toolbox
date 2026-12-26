using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Führt Aktionen aus, schickt nach dem Ende der Sitzung zum Login und behält dabei den Entwurf.</summary>
public sealed class Session(IJSRuntime js, NavigationManager navigation, ToolboxClient toolbox, ModuleFrames frames)
{
    // Nur für diesen Tab und nur, bis er geschlossen wird.
    private const string DraftKey = "toolbox-entwurf";

    private const string SetupKey = "toolbox-einrichtung-spaeter";

    private Guid? _user;
    private bool _setupPostponed;

    /// <summary>Eine Meldung für Vorleser; ausgeben muss sie das Layout.</summary>
    public event Action<string>? Announced;

    /// <summary>Der noch nicht gespeicherte Text. Hier statt auf der Seite, damit er einen Seitenwechsel übersteht.</summary>
    public string Draft { get; set; } = "";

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
            return "Der Browser hat das nicht erlaubt.";
        }
    }

    /// <summary>Führt zur Anmeldung und danach zurück auf diese Seite. Entwürfe bleiben erhalten.</summary>
    /// <returns>Warum das nicht geht; null, wenn der Browser die Seite schon verlässt.</returns>
    public async Task<string?> SignInAgainAsync()
        => await SignInAsync() ? null : "Die Anmeldung ist abgelaufen, und der Text lässt sich "
            + "beim Neuanmelden hier nicht behalten. Melde dich in einem neuen Tab an und speichere dann hier.";

    /// <summary>
    /// Holt den Entwurf nach dem Login zurück, aber nur für den, der ihn getippt hat. Merkt sich dafür auch
    /// den Nutzer: ist die Sitzung erst zu Ende, sagt die Toolbox ihn nicht mehr.
    /// </summary>
    public async Task RestoreDraftAsync()
    {
        try
        {
            _user ??= (await toolbox.GetMeAsync(CancellationToken.None)).Id;
            if (await js.InvokeAsync<string?>("sessionStorage.getItem", DraftKey) is not { } stored)
                return;
            var owner = $"{_user}\n";
            if (stored.StartsWith(owner, StringComparison.Ordinal))
                // Wer inzwischen schon tippt, verliert keins von beiden.
                Draft = stored[owner.Length..] + (Draft.Length == 0 ? "" : $"\n\n{Draft}");
            await js.InvokeVoidAsync("sessionStorage.removeItem", DraftKey);
        }
        catch (ToolboxException)
        {
            // Der Entwurf bleibt gespeichert. Was nicht stimmt, meldet schon das Laden der Liste.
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

    /// <returns>false, wenn der Entwurf dabei verloren ginge; dann bleibt die Seite stehen.</returns>
    private async Task<bool> SignInAsync()
    {
        if (!await frames.HoldDraftsAsync())
            return false;
        try
        {
            if (Draft.Length > 0)
            {
                if (_user is null)
                    return false;
                await js.InvokeVoidAsync("sessionStorage.setItem", DraftKey, $"{_user}\n{Draft}");
            }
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
