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
    /// <summary>Jede Seite mit eigenem Skript, auch künftige.</summary>
    public static TheoryData<string> Pages()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Toolbox.slnx")))
            folder = Path.GetDirectoryName(folder)!;
        return [.. Directory.EnumerateFiles(Path.Combine(folder, "src", "Toolbox.Web", "Pages"), "*.razor.js")
            .Select(file => Path.GetFileName(file)[..^".razor.js".Length])];
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Script_is_put_away(string name)
    {
        foreach (var id in new[] { "bilder", "dokumente" })
            Api.OtherModules.Add(new ModuleInfo(id, true));
        var script = new Script();
        Services.AddSingleton<IJSRuntime>(script);
        IComponent? instance = null;
        var page = Render(builder =>
        {
            builder.OpenComponent(0, typeof(Pdf).Assembly.GetType($"Toolbox.Web.Pages.{name}", throwOnError: true)!);
            builder.AddComponentReferenceCapture(1, component => instance = (IComponent)component);
            builder.CloseComponent();
        });
        Assert.Equal(["import"], script.Calls);

        await page.InvokeAsync(async () => await Assert.IsAssignableFrom<IAsyncDisposable>(instance).DisposeAsync());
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
