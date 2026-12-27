using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Wer weiterklickt, während das Skript einer Seite noch lädt, soll keine Fehlerleiste sehen.</summary>
public sealed class LeavingPageTests : WebTest
{
    [Fact]
    public Task Image_metadata() => Script_is_put_away<ImageMetadata>();

    [Fact]
    public Task Redact() => Script_is_put_away<Redact>();

    [Fact]
    public Task Document_metadata() => Script_is_put_away<DocumentMetadata>();

    [Fact]
    public Task Pdf() => Script_is_put_away<Pdf>();

    [Fact]
    public Task Qr_codes() => Script_is_put_away<QrCodes>();

    private async Task Script_is_put_away<TPage>() where TPage : IComponent, IAsyncDisposable
    {
        foreach (var id in new[] { "bilder", "dokumente" })
            Api.OtherModules.Add(new ModuleInfo(id, true));
        var script = new Script();
        Services.AddSingleton<IJSRuntime>(script);
        var page = Render<TPage>();
        Assert.Equal(["import"], script.Calls);

        await page.InvokeAsync(async () => await page.Instance.DisposeAsync());
        await page.InvokeAsync(script.Loaded.SetResult);

        Assert.Equal(["import", "weg"], script.Calls);
    }

    // Außerhalb der Klasse: Darin hielte der Analyzer den Aufruf für einen ins echte JavaScript.
    private static async ValueTask<T> AnswerAsync<T>(Script script, string function)
    {
        script.Calls.Add(function);
        if (function != "import")
            return default!;
        await script.Loaded.Task;
        return (T)(object)script;
    }

    /// <summary>Der Browser und das Skript zugleich. Es lädt, bis der Test es sagt.</summary>
    private sealed class Script : IJSRuntime, IJSObjectReference
    {
        public TaskCompletionSource Loaded { get; } = new();

        public List<string> Calls { get; } = [];

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => AnswerAsync<T>(this, identifier);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken ct, object?[]? args) => AnswerAsync<T>(this, identifier);

        public ValueTask DisposeAsync()
        {
            Calls.Add("weg");
            return ValueTask.CompletedTask;
        }
    }
}
