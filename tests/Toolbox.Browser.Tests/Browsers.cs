using System.Reflection;
using Microsoft.Playwright;
using Toolbox.Browser.Tests;
using Xunit.Sdk;
using Xunit.v3;

[assembly: AssemblyFixture(typeof(Browsers))]

namespace Toolbox.Browser.Tests;

/// <summary>Die beiden Browser für alle Tests. WebKit steckt auch in Safari.</summary>
public sealed class Browsers : IAsyncLifetime
{
    public const string Chromium = "chromium";
    public const string WebKit = "webkit";

    private readonly Dictionary<string, IBrowser> _browsers = [];
    private IPlaywright? _playwright;

    public async ValueTask InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        foreach (var type in new[] { _playwright.Chromium, _playwright.Webkit })
            if (File.Exists(type.ExecutablePath))
                _browsers[type.Name] = await type.LaunchAsync();
    }

    /// <summary>Fehlt der Browser, fällt der Test aus. Im CI ist das ein Fehler, sonst merkte es niemand.</summary>
    public IBrowser Get(string name)
    {
        if (_browsers.TryGetValue(name, out var browser))
            return browser;
        const string install = "Der Browser fehlt. Einrichten mit: pwsh tests/Toolbox.Browser.Tests/bin/Debug/net11.0/playwright.ps1 install chromium webkit";
        if (Environment.GetEnvironmentVariable("CI") == "true")
            Assert.Fail(install);
        Assert.Skip(install);
        return null!;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _browsers.Values)
            await browser.DisposeAsync();
        _playwright?.Dispose();
    }
}

/// <summary>Lässt den Test in beiden Browsern laufen.</summary>
public sealed class InBothAttribute : DataAttribute
{
    public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(MethodInfo testMethod, DisposalTracker disposalTracker)
        => new([new TheoryDataRow(Browsers.Chromium), new TheoryDataRow(Browsers.WebKit)]);

    public override bool SupportsDiscoveryEnumeration() => true;
}
