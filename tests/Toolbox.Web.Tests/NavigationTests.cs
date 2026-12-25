using Microsoft.AspNetCore.Components;

namespace Toolbox.Web.Tests;

public sealed class NavigationTests
{
    [Route("/"), ToolPage("", "Start")]
    private sealed class Start;

    [Route("/bilder"), ToolPage("bilder", "Konvertieren")]
    private sealed class Convert;

    [Route("/bilder/groesse"), ToolPage("bilder", "Größe", 1)]
    private sealed class Resize;

    [Route("/bilder/groesse"), ToolPage("bilder", "Skalieren", 3)]
    private sealed class ResizeAgain;

    [Route("/bilder/ausschnitt"), ToolPage("bilder", "Ausschnitt", 2)]
    private sealed class Crop;

    [Route("/teilen"), ToolPage("teilen", "Links")]
    private sealed class Share;

    [Route("/connect")]
    private sealed class WithoutArea;

    [Route("/farben"), ToolPage("farben", "Farben")]
    private sealed class UnknownArea;

    // Fängt nur mit denselben Buchstaben an.
    [Route("/bilderrahmen"), ToolPage("bilder", "Rahmen")]
    private sealed class OutsideItsArea;

    // Solche Adressen liefert der Kern nicht aus: nach dem Neuladen käme 404.
    [Route("/bilder/a/b"), ToolPage("bilder", "Tief", 1)]
    private sealed class TooDeep;

    [Route("/neues"), ToolPage("", "Neues", 1)]
    private sealed class BelowTheStartPage;

    [ToolPage("bilder", "Ohne", 1)]
    private sealed class WithoutAddress;

    [Fact]
    public void Only_areas_with_a_page_appear_in_fixed_order()
        => Assert.Equal(
            ["Snippets", "Bilder", "Teilen"],
            new Navigation([typeof(Share), typeof(WithoutArea), typeof(Convert), typeof(Start)]).Areas.Select(a => a.Title));

    [Fact]
    public void Tabs_are_sorted_by_order()
        => Assert.Equal(
            [new("bilder", "Konvertieren"), new("bilder/groesse", "Größe"), new("bilder/ausschnitt", "Ausschnitt")],
            new Navigation([typeof(Crop), typeof(Convert), typeof(Resize), typeof(Start)]).Tabs("bilder"));

    [Fact]
    public void Single_page_has_no_tabs()
    {
        var navigation = new Navigation([typeof(Start), typeof(Convert), typeof(Resize), typeof(Share)]);

        Assert.Empty(navigation.Tabs("teilen"));
        Assert.Empty(navigation.Tabs(""));
        Assert.Empty(navigation.Tabs("connect"));
    }

    [Theory]
    [InlineData("bilder/groesse?a=b#c")]
    [InlineData("bilder?a=b/c")]
    [InlineData("bilder#c")]
    [InlineData("Bilder/")]
    public void Tabs_ignore_query_and_fragment(string path)
    {
        var navigation = new Navigation([typeof(Convert), typeof(Resize)]);

        Assert.Equal(2, navigation.Tabs("bilder").Count);
        Assert.Equal(navigation.Tabs("bilder"), navigation.Tabs(path));
    }

    [Theory]
    [InlineData(typeof(UnknownArea))]
    [InlineData(typeof(OutsideItsArea))]
    [InlineData(typeof(TooDeep))]
    [InlineData(typeof(BelowTheStartPage))]
    [InlineData(typeof(WithoutAddress))]
    public void Broken_pages_are_named(Type page)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new Navigation([typeof(Start), typeof(Convert), page]));

        Assert.Contains(page.Name, error.Message);
    }

    /// <summary>Der Router bricht dann bei jeder Adresse ab, nicht nur bei dieser.</summary>
    [Fact]
    public void Broken_pages_are_named_when_two_share_an_address()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new Navigation([typeof(Convert), typeof(Resize), typeof(ResizeAgain)]));

        Assert.Contains($"{nameof(Resize)} ", error.Message);
        Assert.Contains(nameof(ResizeAgain), error.Message);
    }

    /// <summary>Sonst führte der Bereich in der Leiste auf „Nicht gefunden“.</summary>
    [Fact]
    public void Broken_pages_are_named_when_their_area_has_no_first_page()
        => Assert.Contains(
            nameof(Resize), Assert.Throws<InvalidOperationException>(() => new Navigation([typeof(Resize)])).Message);

    /// <summary>Nennt nur diese vier, damit neue Bereiche hier nichts ändern müssen.</summary>
    [Fact]
    public void The_real_pages_are_valid()
    {
        string[] first = ["Snippets", "Dateien", "Bilder", "Tokens"];

        Assert.Equal(first, new Navigation(typeof(App).Assembly.GetTypes()).Areas.Select(a => a.Title).Intersect(first));
    }
}
