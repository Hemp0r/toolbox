using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Das kleinste Beispiel aus docs/modul-vertrag.md, genau so, wie es dort steht.</summary>
public sealed partial class DocsExampleTests(Browsers browsers) : BrowserTest(browsers)
{
    [Theory, InBoth]
    public async Task Example_from_the_docs_runs(string browser)
    {
        var root = Path.Combine(Toolbox.ModulesDirectory, "zaehler");
        var package = Path.Combine(root, "packages", TestPackages.FolderName);
        Directory.CreateDirectory(Path.Combine(package, "web"));
        var section = (await File.ReadAllTextAsync(Docs(), Ct)).Split("\n## Webseite\n")[1];
        foreach (Match file in Example().Matches(section))
            await File.WriteAllTextAsync(Path.Combine(package, file.Groups[1].Value), file.Groups[2].Value, Ct);
        await File.WriteAllTextAsync(Path.Combine(root, "state.json"),
            $$$"""{"current":{"version":"1.0.0","source":"image","content":"{{{TestPackages.Content}}}"}}""", Ct);

        var page = await OpenAsync(browser, "/generatoren");
        await page.GetByRole(AriaRole.Link, new() { Name = "Zähler" }).ClickAsync();
        var button = page.FrameLocator("iframe[title=Zähler]").GetByRole(AriaRole.Button);
        await button.ClickAsync();
        await button.GetByText("1").WaitForAsync();

        await page.ReloadAsync();
        await button.GetByText("1").WaitForAsync();
    }

    private static string Docs([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "docs", "modul-vertrag.md");

    [GeneratedRegex(@"`([a-z/.]+)`:\n\n```[a-z]+\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex Example();
}
