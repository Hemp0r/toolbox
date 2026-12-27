using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

/// <summary>Die App spricht die erste Sprache des Systems, die sie kann, sonst Englisch. Alle übrigen Tests lesen sie auf Deutsch.</summary>
public sealed class LanguageTests : UiTest
{
    [Theory]
    [InlineData("en-US", "Toolbox setup", "Sign in with browser")]
    [InlineData("de-AT", "Toolbox einrichten", "Im Browser anmelden")]
    [InlineData("fr-FR,de", "Toolbox einrichten", "Im Browser anmelden")]
    [InlineData("fr-FR", "Toolbox setup", "Sign in with browser")]
    public async Task Window_follows_the_system_language(string languages, string title, string button)
    {
        SystemLanguages = languages.Split(',');
        await RunAsync(shell =>
        {
            Assert.Equal(title, shell.Setup!.Title);
            Assert.Contains(button, Find<Button>(shell.Setup, "SignIn").GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("en-GB", "en-GB")]
    [InlineData("de-CH", "de-CH")]
    [InlineData("fr-FR", "en")]
    public async Task Requests_carry_the_language(string system, string expected)
    {
        SystemLanguages = [system];
        await RunAsync(async shell =>
        {
            Type(Find<TextBox>(shell.Setup!, "Address"), "https://toolbox.test");
            Type(Find<TextBox>(shell.Setup!, "Token"), FakeToolbox.Token);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await UntilAsync(() => shell.Panel is not null && Api.Answered > 2);
        });
        Assert.All(Api.Languages, language => Assert.Equal(expected, language));
        Assert.True(Api.Languages.Count > 2);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    public async Task Nothing_is_cut_off(string language)
    {
        SystemLanguages = [language];
        await RunAsync(shell =>
        {
            Assert.Empty(CutOff(shell.Setup!));
            return Task.CompletedTask;
        });
        SetUp();
        Api.Add("x", age: TimeSpan.FromDays(3));
        await RunAsync(async shell =>
        {
            shell.ShowPanel();
            await UntilAsync(() => Items(shell.Panel!).Count == 1);
            Assert.Empty(CutOff(shell.Panel!));
            shell.ShowNotice(new Notice(Explanation.Of(new(Client.ToolboxError.Forbidden, "")), Explanation.Of(new(Client.ToolboxError.NotSignedIn, "")),
                IsError: true, Stays: true, NeedsSignIn: true));
            Assert.Empty(CutOff(shell.Notice!));
        });
    }

    [Theory]
    [InlineData("LANG=de_DE.UTF-8", "de-DE")]
    [InlineData("LANG=de_DE@euro", "de-DE")]
    [InlineData("LANG=en_US.UTF-8 LANGUAGE=fr:de_AT", "fr,de-AT,en-US")]
    [InlineData("LANG=de_DE.UTF-8 LC_MESSAGES=en_GB.UTF-8", "en-GB")]
    [InlineData("LANG=de_DE.UTF-8 LC_MESSAGES=en_GB.UTF-8 LC_ALL=fr_FR", "fr-FR")]
    [InlineData("LC_ALL=C.UTF-8 LANG=de_DE.UTF-8 LANGUAGE=de", "")]
    [InlineData("", "")]
    public void Linux_names_its_languages_in_the_environment(string environment, string expected)
    {
        var variables = environment.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('=')).ToDictionary(e => e[0], e => e[1]);
        Assert.Equal(expected, string.Join(',', Platform.SystemLanguages.OnLinux(variables.GetValueOrDefault)));
    }

    /// <summary>Fragt das echte System dieses Rechners.</summary>
    [Fact]
    public void This_system_names_its_languages()
        => Assert.All(Platform.SystemLanguages.Preferred(), tag => Assert.Matches("^([A-Za-z]{2,3}(-.+)?)?$", tag));

    /// <summary>Texte, die breiter sind als ihr Platz. Was gekürzt werden darf, sagt es mit drei Punkten.</summary>
    private static List<string?> CutOff(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        return [.. window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.TextTrimming == TextTrimming.None
                && (text.TextLayout.Width > text.Bounds.Width + 0.5 || text.TextLayout.Height > text.Bounds.Height + 0.5
                    || text.TranslatePoint(new Point(text.Bounds.Width, 0), window)!.Value.X > window.Bounds.Width))
            .Select(text => text.Text)];
    }
}
