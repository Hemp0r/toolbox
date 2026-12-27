using System.Globalization;
using Bunit;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Zahlen, Daten, Mehrzahl, Reihenfolge und Sätze in beiden Sprachen. Alle übrigen Tests lesen die Seiten auf Deutsch.</summary>
public sealed class LanguageTests : WebTest
{
    private readonly (CultureInfo, CultureInfo) _before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);

    protected override void Dispose(bool disposing)
    {
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = _before;
        base.Dispose(disposing);
    }

    private static void Speak(string language)
        => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);

    [Theory]
    [InlineData("de-DE", 1, "1 Byte")]
    [InlineData("de-DE", 2, "2 Byte")]
    [InlineData("de-DE", 1_500_000, "1,5 MB")]
    [InlineData("en-US", 0, "0 bytes")]
    [InlineData("en-US", 1, "1 byte")]
    [InlineData("en-US", 2, "2 bytes")]
    [InlineData("en-US", 1_500_000, "1.5 MB")]
    public void Sizes_follow_the_language(string language, long bytes, string expected)
    {
        Speak(language);
        Assert.Equal(expected, FileSize.Text(bytes));
    }

    [Theory]
    [InlineData("de-DE", "24.12.2026, 15:04 (UTC)")]
    [InlineData("en-US", "12/24/2026, 3:04 PM (UTC)")]
    [InlineData("en-GB", "24/12/2026, 15:04 (UTC)")]
    public void Dates_follow_the_language(string language, string expected)
    {
        Speak(language);
        // Je nach Betriebssystem steht vor PM ein schmales Leerzeichen.
        Assert.Equal(expected, DocumentDate.Text("2026-12-24T15:04:05Z").Replace('\u202f', ' '));
    }

    [Theory]
    [InlineData("de-DE", "gerade eben", "vor 5 Min.", "gestern", "vor 3 Tagen", "6 Tage", "in 6 Tagen")]
    [InlineData("en-US", "just now", "5 min ago", "yesterday", "3 days ago", "6 days", "in 6 days")]
    public void Times_follow_the_language(
        string language, string now, string minutes, string yesterday, string days, string left, string until)
    {
        Speak(language);
        var time = Clock.GetLocalNow();
        Assert.Equal([now, minutes, yesterday, days], new[] { TimeSpan.Zero, TimeSpan.FromMinutes(5), TimeSpan.FromDays(1), TimeSpan.FromDays(3) }
            .Select(age => RelativeTime.Ago(time - age, time)));
        Assert.Equal((left, until), (RelativeTime.Left(time.AddDays(6), time), RelativeTime.Until(time.AddDays(6), time)));
    }

    [Theory]
    [InlineData("de-DE", "gerade erstellt", "läuft in 90 Tagen ab")]
    [InlineData("en-US", "just created", "expires in 90 days")]
    public void Token_expires_in_a_whole_sentence(string language, string created, string expires)
    {
        Speak(language);
        Api.AddToken("Laptop", TimeSpan.FromDays(90));
        Api.AddToken("Neu", TimeSpan.FromDays(90));
        Api.Tokens[1] = Api.Tokens[1] with { CreatedAt = Clock.GetUtcNow() };

        var page = Render<Tokens>();

        Assert.Contains(expires, page.Markup);
        Assert.Contains(created, page.Markup);
    }

    /// <summary>Punkt und Komma hängen von der Sprache ab, die Reihenfolge der Umlaute nicht.</summary>
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    public async Task Umlauts_are_sorted_with_their_letter(string language)
    {
        Speak(language);
        Api.OtherModules.AddRange([Named("Zeit"), Named("Ätna"), Named("Berg")]);
        var rights = new Rights(new ToolboxClient(new HttpClient(Api) { BaseAddress = new Uri("http://localhost") }));
        await rights.LoadAsync();

        Assert.Equal(["Ätna", "Berg", "Snippets", "Zeit"], rights.Pages.Select(module => module.Title()));

        static ModuleInfo Named(string name) => new(name.ToLowerInvariant(), true, HasPage: true, Name: name);
    }

    [Fact]
    public void Every_area_has_a_title()
        => Assert.All(Areas.All, area => Assert.NotEmpty(area.Title));

    /// <summary>Die Reihenfolge im Satz kommt aus der Übersetzung, die Elemente bleiben.</summary>
    [Theory]
    [InlineData("de-DE", "<bdi>&lt;b&gt;</bdi> von 1.0 auf 2.0 aktualisieren?")]
    [InlineData("en-US", "Update <bdi>&lt;b&gt;</bdi> from 1.0 to 2.0?")]
    public void Elements_move_with_the_sentence(string language, string expected)
    {
        Speak(language);
        Render(Markup.Rich($"Update {Markup.Bdi("<b>")} from {"1.0"} to {"2.0"}?")).MarkupMatches(expected);
    }
}
