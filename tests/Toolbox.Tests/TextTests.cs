using System.Globalization;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Texts;

namespace Toolbox.Tests;

public class TextTests
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    [Theory]
    [InlineData("de-AT,en", "de-AT")]
    [InlineData("en-GB,de", "en-GB")]
    [InlineData("fr,de,en", "de")]
    [InlineData("DE-de", "de-DE")]
    [InlineData("de-Latn-DE", "de-DE")]
    [InlineData("de-x-irgendwas", "de")]
    [InlineData("de-QQ", "de")]
    [InlineData("den,enm,fr", "en")]
    [InlineData("", "en")]
    public void Languages_are_chosen_in_the_order_of_the_client(string preferred, string expected)
        => Assert.Equal(expected, Languages.Choose(preferred.Split(',')).Name);

    [Fact]
    public void Text_is_resolved_when_it_is_shown()
    {
        var text = RejectedException.NotFound().Explanation;

        Assert.Equal("This does not exist, or no longer exists.", text.In(English));
        Assert.Equal("Das gibt es nicht oder nicht mehr.", text.In(German));
    }

    [Fact]
    public void Missing_translation_shows_English()
        => Assert.Equal("No 1,5 here", Text.Of($"No {1.5} here").In(German));

    [Fact]
    public void Braces_in_values_stay()
        => Assert.Equal("{0} and {x}", Text.Of($"{"{0}"} and {"{x}"}").In(German));

    [Fact]
    public void Text_inside_a_text_is_translated()
        => Assert.Equal("1: Das gibt es nicht oder nicht mehr.",
            Text.Of($"{1}: {RejectedException.NotFound().Explanation}").In(German));

    [Fact]
    public void Json_contains_the_resolved_text()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = German;
            Assert.Equal("\"Das gibt es nicht oder nicht mehr.\"", JsonSerializer.Serialize(RejectedException.NotFound().Explanation));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
