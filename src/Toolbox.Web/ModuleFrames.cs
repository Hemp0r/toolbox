using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Toolbox.Web;

/// <param name="Path">Die offene Unterseite mit Abfrage, ohne Schrägstrich am Anfang.</param>
public sealed record FrameTarget(
    string Id, string Version, string Url, Guid UserId, string UserName, IReadOnlyList<string> Roles, string Path);

/// <summary>Ein Knopf, den ein Modul über seiner Seite anbietet.</summary>
public sealed record ModuleAction(string Id, string Name);

/// <summary>Der Weg von Blazor zu wwwroot/frame.js. Dort laufen die Anfragen der Module und liegen ihre Entwürfe.</summary>
public sealed class ModuleFrames(IJSRuntime js) : IPageState
{
    // Steht genauso in frame.js.
    private const string DraftKey = "toolbox-modul-entwuerfe";

    private IJSObjectReference? _script;

    public static string AddressOf(string module) => $"m/{module}";

    /// <returns>Die Unterseite mit Abfrage; null, wenn die Adresse nicht zu diesem Modul gehört.</returns>
    public static string? PathIn(string module, string relativeAddress)
    {
        var address = relativeAddress.Split('#')[0];
        var start = AddressOf(module);
        if (!address.StartsWith(start, StringComparison.Ordinal))
            return null;
        var rest = address[start.Length..];
        return rest switch
        {
            "" or ['?', ..] => rest,
            ['/', ..] => rest[1..],
            _ => null,
        };
    }

    /// <summary>Beginnt, dem Modul zu antworten, und lädt dann seine Seite.</summary>
    /// <returns>Damit steuert der Aufrufer den Rahmen, über <see cref="CallAsync"/>; null, wenn es nicht geht.</returns>
    public async Task<IJSObjectReference?> AttachAsync<T>(ElementReference iframe, DotNetObjectReference<T> frame, FrameTarget target)
        where T : class
    {
        try
        {
            _script ??= await js.InvokeAsync<IJSObjectReference>("import", "./frame.js");
            return await _script.InvokeAsync<IJSObjectReference>("attach", iframe, frame, target);
        }
        catch (JSException)
        {
            return null;
        }
    }

    /// <summary>Ruft etwas am Rahmen oder am Skript auf. Scheitert es, läuft die Seite weiter.</summary>
    public static async Task CallAsync(IJSObjectReference target, string function, params object?[] args)
    {
        try
        {
            await target.InvokeVoidAsync(function, args);
        }
        catch (JSException)
        {
            // Siehe oben.
        }
    }

    /// <summary>Ein Dialog des Browsers: Er hält den Fokus fest, schließt mit Escape und gibt den Fokus danach zurück.</summary>
    public Task ShowDialogAsync(ElementReference dialog) => CallAsync(_script!, "showDialog", dialog);

    public Task CloseDialogAsync(ElementReference dialog) => CallAsync(_script!, "closeDialog", dialog);

    /// <summary>Hebt die Entwürfe der Module über die Anmeldung hinweg auf.</summary>
    /// <returns>false, wenn sie dabei verloren gingen.</returns>
    public async Task<bool> HoldDraftsAsync()
    {
        try
        {
            // Ohne das Skript war noch kein Modul offen, dann gibt es auch keine.
            return _script is null || await _script.InvokeAsync<bool>("holdDrafts");
        }
        catch (JSException)
        {
            return false;
        }
    }

    public async Task ClearAsync()
    {
        try
        {
            await js.InvokeVoidAsync("sessionStorage.removeItem", DraftKey);
        }
        catch (JSException)
        {
            // Der Browser verbietet das Speichern, dann steht dort auch nichts.
        }
        if (_script is not null)
            await CallAsync(_script, "clearDrafts");
    }
}
