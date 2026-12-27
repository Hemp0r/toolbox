using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.ViewModels;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

public sealed class SetupTests : UiTest
{
    private static void Fill(SetupWindow setup, string token = FakeToolbox.Token)
    {
        Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
        Type(Find<TextBox>(setup, "Token"), token);
    }

    private static Task ErrorAsync(SetupWindow setup, string start)
        => UntilAsync(() => Find<TextBlock>(setup, "Error") is { IsVisible: true, Text: { } text } && text.StartsWith(start));

    [Fact]
    public async Task First_start_asks_then_connects()
    {
        await RunAsync(async shell =>
        {
            var setup = shell.Setup!;
            Assert.True(Find<TextBox>(setup, "Address").IsFocused);
            Fill(setup);
            Click(Find<Button>(setup, "Connect"));
            await UntilAsync(() => shell.Panel is { IsVisible: true });
            Assert.Null(shell.Setup);
            Assert.Null(shell.Notice);
        });
        Assert.Equal(FakeToolbox.Address, SavedSettings!.Address);
        Assert.Equal(FakeToolbox.Secret, Secrets.Token);
        Assert.Equal(2, Hotkeys.Registered.Count);
        Assert.True(Autostart.Enabled);
    }

    [Fact]
    public Task Wrong_token_is_explained_in_the_window() => RunAsync(async shell =>
    {
        Fill(shell.Setup!, "tbx_falsch");
        Press(shell.Setup!, Key.Enter);
        await ErrorAsync(shell.Setup!, "Das Token ist falsch oder abgelaufen.");
        Assert.True(Find<Button>(shell.Setup!, "Connect").IsEnabled);
        Assert.Null(SavedSettings);
        Assert.False(Autostart.Enabled);
    });

    [Fact]
    public Task Token_is_never_shown() => RunAsync(shell =>
    {
        Assert.Equal('•', Find<TextBox>(shell.Setup!, "Token").PasswordChar);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Closing_while_it_checks_saves_nothing() => RunAsync(async shell =>
    {
        var answer = new TaskCompletionSource();
        Api.Delay = answer.Task;
        Fill(shell.Setup!);
        var setup = shell.Setup!;
        var model = (SetupViewModel)setup.DataContext!;
        Click(Find<Button>(setup, "Connect"));
        await UntilAsync(() => Api.Requests.Count == 1);
        Assert.False(Find<Button>(setup, "Connect").IsEnabled);
        setup.Close();
        answer.SetResult();
        await UntilAsync(() => !model.IsBusy);
        Assert.Null(SavedSettings);
        Assert.Null(Secrets.Token);
        Assert.Null(shell.Panel);
    });

    [Fact]
    public async Task Pressing_a_new_combination_sets_it()
    {
        SetUp();
        await RunAsync(async shell =>
        {
            shell.ShowSetup();
            // Sonst löst die alte Kombination beim Eintragen das Senden aus.
            Assert.Empty(Hotkeys.Registered);
            var setup = shell.Setup!;
            var box = Find<HotkeyBox>(setup, "SendKey");
            box.Focus();
            Press(setup, Key.X, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(Shortcuts.Display(Hotkey.Parse("Ctrl+Shift+X")!), box.Text);
            Press(setup, Key.Y);
            Press(setup, Key.Tab);
            Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), box.Hotkey);
            Assert.False(box.IsFocused);

            Click(Find<Button>(setup, "Connect"));
            await UntilAsync(() => shell.Setup is null);
            Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), Hotkeys.Registered[HotkeyAction.Send]);
        });
        Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), SavedSettings!.Send);
        Assert.Equal(FakeToolbox.Secret, Secrets.Token);
    }

    [Fact]
    public Task Combination_every_app_uses_is_refused() => RunAsync(shell =>
    {
        var setup = shell.Setup!;
        var box = Find<HotkeyBox>(setup, "SendKey");
        var error = Find<TextBlock>(setup, "Error");
        box.Focus();
        Press(setup, Key.V, RawInputModifiers.Meta);
        Assert.Equal(Hotkey.DefaultSend, box.Hotkey);
        Assert.StartsWith(Shortcuts.Display(new Hotkey(KeyModifiers.Meta, Key.V)), error.Text);

        Press(setup, Key.X, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.False(error.IsVisible);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_while_it_saves_keeps_the_hotkeys_and_a_newer_window(bool reopen)
    {
        SetUp();
        Secrets.MayWrite.Reset();
        var key = Hotkey.Parse("Ctrl+Shift+X")!;
        await RunAsync(async shell =>
        {
            shell.ShowSetup();
            var model = (SetupViewModel)shell.Setup!.DataContext!;
            model.Send = key;
            // Nur was sich ändert, kommt in den Schlüsselbund.
            (model.Address, model.Token) = ("https://neu.test", FakeToolbox.Token);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await UntilAsync(() => Secrets.Writing);
            shell.Setup!.Close();
            await UntilAsync(() => shell.Setup is null);
            if (reopen)
                shell.ShowSetup();
            var second = shell.Setup;

            Secrets.MayWrite.Set();
            await UntilAsync(() => !model.IsBusy);
            if (reopen)
            {
                Assert.Same(second, shell.Setup);
                Assert.True(second!.IsVisible);
                Assert.Empty(Hotkeys.Registered);
                second.Close();
            }
            await UntilAsync(() => Hotkeys.Registered.GetValueOrDefault(HotkeyAction.Send) == key);
            Assert.Null(shell.Panel);
        });
        Assert.Equal(key, SavedSettings!.Send);
    }

    [Fact]
    public Task Fits_on_a_small_screen() => RunAsync(async shell =>
    {
        var setup = shell.Setup!;
        setup.FitTo(400);
        await UntilAsync(() => setup.Bounds.Height <= 400);
        var connect = Find<Button>(setup, "Connect");
        await UntilAsync(() => Bottom(connect) <= setup.Bounds.Height);
        var autostart = Find<CheckBox>(setup, "Autostart");
        Assert.True(Bottom(autostart) > setup.Bounds.Height);

        setup.MouseWheel(new Point(240, 150), new Vector(0, -50));
        await UntilAsync(() => Bottom(autostart) < Bottom(connect));
        // Auch mit der Tastatur kommt jedes Feld in Sicht.
        foreach (var name in new[] { "Token", "Autostart", "Address" })
        {
            var field = setup.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
            field.Focus();
            await UntilAsync(() => field.TranslatePoint(default, setup)!.Value.Y >= 0 && Bottom(field) < Bottom(connect));
        }

        double Bottom(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height), setup)!.Value.Y;
    });

    [Fact]
    public async Task Closing_the_settings_changes_nothing()
    {
        SetUp();
        await RunAsync(async shell =>
        {
            shell.ShowSetup();
            Assert.Equal("https://toolbox.test", Find<TextBox>(shell.Setup!, "Address").Text);
            Assert.False(Find<CheckBox>(shell.Setup!, "Autostart").IsChecked);
            shell.Setup!.Close();
            await UntilAsync(() => shell.Setup is null);
            Assert.Equal(Hotkey.DefaultSend, Hotkeys.Registered[HotkeyAction.Send]);
            Assert.Null(shell.Panel);
        });
    }

    [Fact]
    public async Task Expired_token_can_be_replaced_in_the_settings()
    {
        SetUp();
        Secrets.Token = "https://toolbox.test/ tbx_abgelaufen";
        await RunAsync(async shell =>
        {
            shell.ShowPanel();
            Click(Find<Button>(shell.Panel!, "OpenSettings"));
            await UntilAsync(() => shell.Setup is not null);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await ErrorAsync(shell.Setup!, "Das Token ist falsch oder abgelaufen.");

            Type(Find<TextBox>(shell.Setup!, "Token"), FakeToolbox.Token);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await UntilAsync(() => shell.Setup is null);
        });
        Assert.Equal(FakeToolbox.Secret, Secrets.Token);
    }

    [Fact]
    public async Task Connects_through_the_browser()
    {
        await RunAsync(async shell =>
        {
            var setup = shell.Setup!;
            Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
            Press(setup, Key.Enter);
            await WaitingAsync(setup);
            Assert.False(Find<Button>(setup, "SignIn").IsEnabled);
            Assert.False(Find<Button>(setup, "Connect").IsVisible);
            Assert.True(Find<Button>(setup, "Cancel").IsFocused);

            await Browser.AnswerAsync();
            await UntilAsync(() => shell.Panel is { IsVisible: true });
            Assert.Null(shell.Setup);
            // Sonst fiele nicht auf, wenn jemand anders mit seinem Konto bestätigt hat.
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Verbunden als Anna", Find<TextBlock>(shell.Notice!, "Heading").Text);
            Assert.DoesNotContain("bisherige", Find<TextBlock>(shell.Notice!, "Detail").Text);
            Assert.True(Find<Button>(shell.Notice!, "Dismiss").IsVisible);
        });
        Assert.Equal(FakeToolbox.Address, SavedSettings!.Address);
        Assert.Equal(FakeToolbox.Secret, Secrets.Token);
        Assert.Equal(2, Hotkeys.Registered.Count);
        Assert.True(Autostart.Enabled);
    }

    [Fact]
    public Task Cancelling_stops_listening_and_allows_another_try() => RunAsync(async shell =>
    {
        var setup = shell.Setup!;
        Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
        Click(Find<Button>(setup, "SignIn"));
        await WaitingAsync(setup);
        var state = Browser.Value("state");
        // Ein zweiter Klick, solange die App wartet, öffnet nichts.
        Click(Find<Button>(setup, "SignIn"));
        Assert.Single(Browser.Opened);

        Press(setup, Key.Escape);
        await UntilAsync(() => Find<Button>(setup, "SignIn").IsEnabled);
        Assert.True(Browser.StopsListening());
        Assert.False(Find<Button>(setup, "Cancel").IsVisible);
        Assert.False(Find<TextBlock>(setup, "Error").IsVisible);
        Assert.True(Find<Button>(setup, "SignIn").IsFocused);
        Assert.True(setup.IsVisible);

        Click(Find<Button>(setup, "SignIn"));
        await UntilAsync(() => Browser.Opened.Count == 2);
        Assert.NotEqual(state, Browser.Value("state"));
        await Browser.AnswerAsync();
        await UntilAsync(() => shell.Panel is not null);
    });

    [Fact]
    public Task Closing_setup_stops_listening() => RunAsync(async shell =>
    {
        var setup = shell.Setup!;
        Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
        Click(Find<Button>(setup, "SignIn"));
        await WaitingAsync(setup);
        setup.Close();
        await UntilAsync(() => !Browser.CanConnect());
        Assert.Null(shell.Notice);
        Assert.Null(SavedSettings);
        Assert.Empty(Api.Requests);
    });

    /// <summary>Ab der Bestätigung im Browser gibt es ein Token. Es soll nicht unbemerkt übrig bleiben.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_setup_after_the_confirmation_still_finishes(bool fails)
    {
        var answer = new TaskCompletionSource();
        Api.Delay = answer.Task;
        await RunAsync(async shell =>
        {
            var setup = shell.Setup!;
            Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
            Click(Find<Button>(setup, "SignIn"));
            await WaitingAsync(setup);
            var page = Browser.AnswerAsync();
            await UntilAsync(() => Api.Requests.Count == 1);
            Assert.False(Find<Button>(setup, "Cancel").IsVisible);
            setup.Close();
            Secrets.Broken = fails;
            answer.SetResult();
            await UntilAsync(() => page.IsCompleted);
            if (fails)
            {
                await UntilAsync(() => shell.Notice is not null);
                Assert.Contains("Widerrufe auf der Webseite", Find<TextBlock>(shell.Notice!, "Detail").Text);
            }
            else
            {
                await UntilAsync(() => Hotkeys.Registered.Count == 2 && shell.Notice is not null);
                Assert.Equal("Verbunden als Anna", Find<TextBlock>(shell.Notice!, "Heading").Text);
            }
            Assert.True(Find<Button>(shell.Notice!, "Dismiss").IsVisible);
            Assert.Null(shell.Panel);
        });
        Assert.Equal(fails ? null : FakeToolbox.Secret, Secrets.Token);
    }

    [Fact]
    public Task Enter_uses_the_token_once_there_is_one() => RunAsync(shell =>
    {
        var setup = shell.Setup!;
        var (signIn, connect) = (Find<Button>(setup, "SignIn"), Find<Button>(setup, "Connect"));
        Assert.Equal((true, false), (signIn.IsDefault, connect.IsDefault));
        Assert.Contains("primary", signIn.Classes);
        Assert.Contains("outline", connect.Classes);
        Fill(setup);
        Assert.Equal((false, true), (signIn.IsDefault, connect.IsDefault));
        Assert.Contains("outline", signIn.Classes);
        Assert.Contains("primary", connect.Classes);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task Changing_a_setting_needs_no_browser()
    {
        SetUp();
        await RunAsync(async shell =>
        {
            shell.ShowSetup();
            var connect = Find<Button>(shell.Setup!, "Connect");
            Assert.True(connect.IsDefault);
            Assert.Contains(connect.GetVisualDescendants().OfType<TextBlock>(), t => t is { Text: "Speichern", IsVisible: true });
            Press(shell.Setup!, Key.Enter);
            await UntilAsync(() => shell.Setup is null);
        });
        Assert.Empty(Browser.Opened);
    }

    [Theory]
    [InlineData("https://toolbox.test", "Das bisherige Token gilt möglicherweise noch.")]
    [InlineData("https://neu.test", "Das bisherige Token gilt auf https://toolbox.test möglicherweise noch.")]
    public async Task Replacing_a_working_token_says_that_the_old_one_may_stay_valid(string address, string hint)
    {
        SetUp();
        await RunAsync(async shell =>
        {
            shell.ShowSetup();
            Type(Find<TextBox>(shell.Setup!, "Address"), address);
            Click(Find<Button>(shell.Setup!, "SignIn"));
            await WaitingAsync(shell.Setup!);
            await Browser.AnswerAsync();
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Verbunden als Anna", Find<TextBlock>(shell.Notice!, "Heading").Text);
            Assert.Contains(hint, Find<TextBlock>(shell.Notice!, "Detail").Text);
            Assert.True(Find<Button>(shell.Notice!, "Dismiss").IsVisible);
            Assert.NotNull(shell.Panel);
        });
    }

    [Fact]
    public async Task Settings_show_the_account()
    {
        await RunAsync(async shell =>
        {
            Assert.False(Find<TextBlock>(shell.Setup!, "Account").IsVisible);
            Fill(shell.Setup!);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await UntilAsync(() => shell.Setup is null);
        });
        await RunAsync(shell =>
        {
            shell.ShowSetup();
            var account = Find<TextBlock>(shell.Setup!, "Account");
            Assert.True(account.IsVisible);
            Assert.Equal("Verbunden als Anna", account.Text);
            shell.Setup!.Close();
            shell.ShowSetup("Das Token ist abgelaufen oder widerrufen.");
            Assert.False(Find<TextBlock>(shell.Setup!, "Account").IsVisible);
            return Task.CompletedTask;
        });
    }

    private Task WaitingAsync(SetupWindow setup)
        => UntilAsync(() => Browser.Opened.Count > 0 && Find<Button>(setup, "Cancel").IsVisible);

    [Fact]
    public Task Sending_before_setup_opens_it() => RunAsync(async shell =>
    {
        await UntilAsync(() => shell.Notice is not null);
        Assert.NotNull(shell.Setup);
        Assert.Equal(
            "Die App ist noch nicht mit der Toolbox verbunden.", Find<TextBlock>(shell.Notice!, "Detail").Text);
    }, AppCommand.Send);

    [Fact]
    public async Task Locked_secret_store_is_explained()
    {
        SetUp();
        Secrets.Broken = true;
        await RunAsync(shell =>
        {
            Assert.Equal("Der Schlüsselbund ist gesperrt.", Find<TextBlock>(shell.Setup!, "Error").Text);
            // Eingerichtet ist die App ja schon, und zwar ohne Autostart.
            Assert.False(Find<CheckBox>(shell.Setup!, "Autostart").IsChecked);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Offers_only_what_the_system_can_do()
    {
        Hotkeys.Supported = Autostart.Supported = false;
        await RunAsync(async shell =>
        {
            var setup = shell.Setup!;
            Assert.All(setup.GetVisualDescendants().OfType<HotkeyBox>(), box => Assert.False(box.IsEffectivelyVisible));
            Assert.True(Find<TextBlock>(setup, "NoHotkeys").IsVisible);
            Assert.False(Find<CheckBox>(setup, "Autostart").IsVisible);

            Fill(setup);
            Click(Find<Button>(setup, "Connect"));
            await UntilAsync(() => shell.Panel is not null);
            Assert.Null(shell.Notice);
        });
    }

    [Fact]
    public Task Everything_is_big_enough() => RunAsync(shell =>
    {
        Assert.All(
            shell.Setup!.GetVisualDescendants().OfType<Control>().Where(c => c is Button { IsVisible: true } or TextBox),
            c => Assert.True(c.Bounds.Height >= 44, c.Name));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Checking_the_secret_store_does_not_point_to_the_browser() => RunAsync(async shell =>
    {
        Secrets.MayCheck.Reset();
        var setup = shell.Setup!;
        Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
        Click(Find<Button>(setup, "SignIn"));
        await UntilAsync(() => Find<Button>(setup, "Cancel").IsVisible);
        Assert.Equal("Schlüsselbund wird geprüft …", Text());
        Secrets.MayCheck.Set();
        await WaitingAsync(setup);
        Assert.Equal("Bestätige im Browser …", Text());
        await Browser.AnswerAsync();
        await UntilAsync(() => shell.Panel is not null);

        string? Text() => Find<Button>(setup, "SignIn").GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsVisible).Text;
    });

    /// <summary>Sonst stünde da ein Konto, das die App nicht mehr benutzt.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_sign_in_replaces_the_earlier_result_but_not_the_token_to_revoke(bool otherNoticeShown)
    {
        SetUp();
        await RunAsync(async shell =>
        {
            await SignInAgain(shell, "Anna");
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Verbunden als Anna", Heading(shell));
            if (otherNoticeShown)
                shell.ShowNotice(new Notice("Kurz", null, false));

            await SignInAgain(shell, "Berta");
            await UntilAsync(() => shell.Notice is not null && Heading(shell) == "Verbunden als Berta");
            await SignInAgain(shell, "Clara");
            await UntilAsync(() => shell.Notice is not null && Heading(shell) == "Verbunden als Clara");

            // Von den ersten beiden bleibt nur, dass es noch alte Tokens geben kann, und das einmal.
            Click(Find<Button>(shell.Notice!, "Dismiss"));
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Altes Token widerrufen", Heading(shell));
            Assert.Contains("https://toolbox.test", Find<TextBlock>(shell.Notice!, "Detail").Text);
            Click(Find<Button>(shell.Notice!, "Dismiss"));
            await UntilAsync(() => shell.Notice is null);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.Notice);
        });
    }

    [Fact]
    public async Task Connecting_with_a_token_also_replaces_the_earlier_result()
    {
        await RunAsync(async shell =>
        {
            await SignInAgain(shell, "Anna");
            await UntilAsync(() => shell.Notice is not null);
            shell.ShowSetup();
            Type(Find<TextBox>(shell.Setup!, "Token"), FakeToolbox.Token);
            Click(Find<Button>(shell.Setup!, "Connect"));
            await UntilAsync(() => shell.Setup is null);
            await UntilAsync(() => shell.Notice is null);
        });
    }

    [Fact]
    public async Task Failed_sign_in_leaves_its_token_to_revoke_behind()
    {
        await RunAsync(async shell =>
        {
            var answer = new TaskCompletionSource();
            Api.Delay = answer.Task;
            Api.MeAnswer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
            var setup = shell.Setup!;
            Type(Find<TextBox>(setup, "Address"), "https://toolbox.test");
            Click(Find<Button>(setup, "SignIn"));
            await WaitingAsync(setup);
            var page = Browser.AnswerAsync();
            await UntilAsync(() => Api.Requests.Count > 0);
            setup.Close();
            answer.SetResult();
            await page;
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Nicht verbunden", Heading(shell));

            Api.MeAnswer = null;
            await SignInAgain(shell, "Anna");
            await UntilAsync(() => Heading(shell) == "Verbunden als Anna");
            Click(Find<Button>(shell.Notice!, "Dismiss"));
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Altes Token widerrufen", Heading(shell));
            // Der neueste Eintrag ist jetzt der, den die App benutzt.
            Assert.DoesNotContain("neuesten", Find<TextBlock>(shell.Notice!, "Detail").Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escape_closes_a_staying_notice_before_the_window(bool inSetup)
    {
        SetUp();
        await RunAsync(async shell =>
        {
            if (inSetup)
                shell.ShowSetup();
            else
                shell.ShowPanel();
            var window = (Window?)shell.Setup ?? shell.Panel!;
            shell.ShowNotice(new Notice("Wichtig", null, false, Stays: true));
            Press(window, Key.Escape);
            await UntilAsync(() => shell.Notice is null);
            Assert.True(window.IsVisible);

            // Einer, der von selbst verschwindet, stört nicht.
            shell.ShowNotice(new Notice("Kurz", null, false));
            Press(window, Key.Escape);
            Assert.NotNull(shell.Notice);
            Assert.Equal(inSetup, window.IsVisible);
        });
    }

    private async Task SignInAgain(Shell shell, string account)
    {
        Api.Account = account;
        shell.ShowSetup();
        var opened = Browser.Opened.Count;
        Type(Find<TextBox>(shell.Setup!, "Address"), "https://toolbox.test");
        Click(Find<Button>(shell.Setup!, "SignIn"));
        await UntilAsync(() => Browser.Opened.Count > opened);
        await Browser.AnswerAsync();
        await UntilAsync(() => shell.Setup is null);
    }

    private static string? Heading(Shell shell) => shell.Notice is { } notice ? Find<TextBlock>(notice, "Heading").Text : null;
}
