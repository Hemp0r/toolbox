using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class PasswordsPageTests : WebTest
{
    private static string Shown(IRenderedComponent<Passwords> page) => page.Find(".erzeugt").TextContent;

    private static IElement Input(IRenderedComponent<Passwords> page, string label)
        => page.FindAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!;

    /// <summary>Wie im Browser: erst jedes Zeichen, dann beim Verlassen des Feldes noch einmal das Ganze.</summary>
    private static void Enter(IRenderedComponent<Passwords> page, string label, string text)
    {
        Input(page, label).Input(text);
        Input(page, label).Change(text);
    }

    private static IRenderedComponent<Passwords> OpenPassphrase(PasswordsPageTests test)
    {
        var page = test.Render<Passwords>();
        Input(page, "Passphrase").Change("on");
        return page;
    }

    [Fact]
    public void A_password_with_20_characters_is_there_at_once()
    {
        var said = Announcements();
        var page = Render<Passwords>();

        Assert.Equal("Passwort", page.Find("h1").TextContent);
        Assert.Equal(20, Shown(page).Length);
        Assert.Equal("20", Input(page, "Länge").GetAttribute("value"));
        Assert.Empty(said);
        Assert.Empty(Api.Requests);
    }

    [Fact]
    public void New_and_every_setting_give_another_one()
    {
        var page = Render<Passwords>();
        var seen = new HashSet<string> { Shown(page) };

        Button(page, "Neu").Click();
        Assert.True(seen.Add(Shown(page)));
        Enter(page, "Länge", "24");
        Assert.True(seen.Add(Shown(page)));
        Assert.Equal(24, Shown(page).Length);
        Input(page, "Sonderzeichen").Change(false);
        Assert.True(seen.Add(Shown(page)));
        Assert.All(Shown(page), c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        Input(page, "Verwechselbare Zeichen weglassen").Change(true);
        Assert.True(seen.Add(Shown(page)));
        Assert.DoesNotContain(Shown(page), c => "Il1|Oo0".Contains(c));
    }

    [Fact]
    public void Passphrase_has_its_own_settings()
    {
        var page = OpenPassphrase(this);

        Assert.Equal(6, Shown(page).Split('-').Length);
        Assert.Equal("6", Input(page, "Wörter").GetAttribute("value"));
        Assert.Equal(["-", " ", ".", "_"], page.FindAll("option").Select(o => o.GetAttribute("value")));
        Assert.DoesNotContain(page.FindAll("label"), l => l.TextContent.Trim() is "Länge" or "Ziffern");

        page.Find("select").Change(" ");
        Assert.Equal(6, Shown(page).Split(' ').Length);
        Enter(page, "Wörter", "4");
        Assert.Equal(4, Shown(page).Split(' ').Length);
        Input(page, "Große Anfangsbuchstaben").Change(true);
        Assert.All(Shown(page).Split(' '), word => Assert.True(char.IsAsciiLetterUpper(word[0])));
        Input(page, "Mit einer Ziffer").Change(true);
        Assert.Single(Shown(page), char.IsAsciiDigit);
    }

    [Theory]
    [InlineData("0", 8)]
    [InlineData("7", 8)]
    [InlineData("-5", 8)]
    [InlineData("9999", 128)]
    [InlineData("99999999999", 128)]
    [InlineData("", 24)]
    [InlineData("abc", 24)]
    public void Length_stays_within_its_limits(string typed, int expected)
    {
        var page = Render<Passwords>();
        Enter(page, "Länge", "24");

        // Während des Tippens bleibt das Feld in Ruhe, sonst ließe sich keine 30 eingeben.
        Input(page, "Länge").Input(typed);
        Assert.Equal(24, Shown(page).Length);
        Input(page, "Länge").Change(typed);

        Assert.Equal(expected, Shown(page).Length);
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), Input(page, "Länge").GetAttribute("value"));
    }

    [Theory]
    [InlineData("3", 4)]
    [InlineData("11", 10)]
    [InlineData("", 6)]
    public void Number_of_words_stays_within_its_limits(string typed, int expected)
    {
        var page = OpenPassphrase(this);

        Enter(page, "Wörter", typed);

        Assert.Equal(expected, Shown(page).Split('-').Length);
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), Input(page, "Wörter").GetAttribute("value"));
    }

    /// <summary>Sonst änderte erst das Verlassen des Feldes das Passwort, also der Klick auf „Kopieren“.</summary>
    [Fact]
    public void Length_counts_while_typing_and_leaving_the_field_changes_nothing()
    {
        var page = Render<Passwords>();

        Input(page, "Länge").Input("30");
        var password = Shown(page);
        Assert.Equal(30, password.Length);
        Input(page, "Länge").Change("30");

        Assert.Equal(password, Shown(page));
    }

    [Fact]
    public void Last_group_cannot_be_unchosen()
    {
        var page = Render<Passwords>();
        string[] groups = ["Kleinbuchstaben", "Großbuchstaben", "Ziffern", "Sonderzeichen"];
        Assert.All(groups, group => Assert.False(Input(page, group).HasAttribute("disabled")));

        foreach (var group in groups[..3])
            Input(page, group).Change(false);

        Assert.True(Input(page, "Sonderzeichen").HasAttribute("disabled"));
        Assert.Equal(20, Shown(page).Length);
        Input(page, "Ziffern").Change(true);
        Assert.False(Input(page, "Sonderzeichen").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData("8", "51 Bit. Für Wichtiges zu schwach.")]
    [InlineData("10", "64 Bit. Gut für Konten im Internet.")]
    [InlineData("13", "83 Bit. Stark, auch für Verschlüsselung.")]
    public void Strength_is_explained(string length, string expected)
    {
        var page = Render<Passwords>();
        Assert.Equal("128 Bit. Stark, auch für Verschlüsselung.", page.Find(".staerke").TextContent);

        Enter(page, "Länge", length);

        Assert.Equal(expected, page.Find(".staerke").TextContent);
    }

    [Fact]
    public void Default_passphrase_has_77_bits()
        => Assert.Equal("77 Bit. Gut für Konten im Internet.", OpenPassphrase(this).Find(".staerke").TextContent);

    [Fact]
    public async Task Copying_takes_exactly_what_is_shown()
    {
        var copy = JSInterop.SetupVoid("toolbox.copy", _ => true);
        var page = Render<Passwords>();
        Button(page, "Neu").Click();

        Button(page, "Kopieren").Click();

        var source = ((DotNetObjectReference<ClipboardSource>)copy.Invocations.Single().Arguments[0]!).Value;
        Assert.Equal(Shown(page), await source.ReadAsync());
    }

    [Fact]
    public void Copied_belongs_to_the_old_password()
    {
        JSInterop.SetupVoid("toolbox.copy", _ => true).SetVoidResult();
        var page = Render<Passwords>();
        Button(page, "Kopieren").Click();
        Assert.True(HasButton(page, "Kopiert"));

        Button(page, "Neu").Click();

        Assert.True(HasButton(page, "Kopieren"));
    }

    [Fact]
    public void Refused_copying_is_explained()
    {
        JSInterop.SetupVoid("toolbox.copy", _ => true).SetException(new JSException("nein"));
        var page = Render<Passwords>();

        Button(page, "Kopieren").Click();

        Assert.Equal("Der Browser hat das nicht erlaubt.", page.Find("[role=alert]").TextContent);
        Button(page, "Neu").Click();
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public async Task Leaving_the_page_forgets_the_password()
    {
        var before = Shown(Render<Passwords>());
        await DisposeComponentsAsync();

        Assert.NotEqual(before, Shown(Render<Passwords>()));
        Assert.Empty(JSInterop.Invocations);
        Assert.Equal("http://localhost/", Address);
    }

    /// <summary>Im Raum soll niemand mithören; auch der Knopf „Kopieren“ verweist deshalb nicht auf das Passwort.</summary>
    [Fact]
    public void Screen_readers_hear_only_that_there_is_a_new_one()
    {
        var said = Announcements();
        var page = Render<Passwords>();

        Button(page, "Neu").Click();
        Enter(page, "Länge", "30");

        Assert.Equal(["Neues Passwort", "Neues Passwort"], said);
        for (var element = page.Find(".erzeugt"); element is not null; element = element.ParentElement!)
        {
            Assert.False(element.HasAttribute("aria-live"));
            Assert.False(element.HasAttribute("role"));
            Assert.NotEqual("OUTPUT", element.TagName);
        }
        Assert.False(Button(page, "Kopieren").HasAttribute("aria-describedby"));
    }
}
