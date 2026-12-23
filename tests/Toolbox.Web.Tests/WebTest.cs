using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Client;

namespace Toolbox.Web.Tests;

/// <summary>Die Seiten mit nachgestellter API, festen Zeiten und ohne Browser.</summary>
public abstract class WebTest : BunitContext
{
    protected const string DraftKey = "toolbox-entwurf";

    protected WebTest()
    {
        Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        Api = new FakeApi(Clock);
        Services.AddSingleton<TimeProvider>(Clock);
        Services.AddSingleton(new ToolboxClient(new HttpClient(Api) { BaseAddress = new Uri("http://localhost") }));
        Services.AddScoped<Session>();
        JSInterop.Setup<string?>("sessionStorage.getItem", DraftKey).SetResult(null);
        JSInterop.SetupVoid("sessionStorage.setItem", _ => true).SetVoidResult();
        JSInterop.SetupVoid("sessionStorage.removeItem", DraftKey).SetVoidResult();
    }

    private protected FakeApi Api { get; }

    protected FakeTimeProvider Clock { get; } =
        new(DateTimeOffset.Parse("2026-12-24T12:00:00Z", CultureInfo.InvariantCulture));

    protected string Address => Services.GetRequiredService<NavigationManager>().Uri;

    protected int Calls(string identifier) => JSInterop.Invocations[identifier].Count;

    /// <summary>Der Knopf mit genau dieser Beschriftung, sichtbar oder für Vorleser.</summary>
    protected static IElement Button<T>(IRenderedComponent<T> page, string label) where T : IComponent
        => page.FindAll("button").Single(b => Label(b) == label);

    protected static IElement Button(IElement parent, string label)
        => parent.QuerySelectorAll("button").Single(b => Label(b) == label);

    protected static bool HasButton<T>(IRenderedComponent<T> page, string label) where T : IComponent
        => page.FindAll("button").Any(b => Label(b) == label);

    private static string Label(IElement button) => button.GetAttribute("aria-label") ?? button.TextContent.Trim();
}
