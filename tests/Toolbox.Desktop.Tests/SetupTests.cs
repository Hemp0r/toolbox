using System.Net;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

public sealed class SetupTests : UiTest
{
    private static async Task FillAsync(SetupWindow setup, string token = FakeToolbox.Token)
    {
        await TypeAsync(Find<TextBox>(setup, "Address"), "https://toolbox.test");
        await TypeAsync(Find<TextBox>(setup, "Token"), token);
    }

    [Fact]
    public async Task First_start_asks_then_connects()
    {
        await RunAsync(async shell =>
        {
            var setup = shell.Setup!;
            Assert.True(Find<TextBox>(setup, "Address").IsFocused);
            await FillAsync(setup);
            await ClickAsync(Find<Button>(setup, "Connect"));
            Assert.Null(shell.Setup);
            Assert.True(shell.Panel!.IsVisible);
            Assert.Null(shell.Notice);
        });
        Assert.Equal(FakeToolbox.Address, SavedSettings!.Address);
        Assert.Equal(FakeToolbox.Token, Secrets.Token);
        Assert.Equal(2, Hotkeys.Registered.Count);
        Assert.True(Autostart.Enabled);
    }

    [Fact]
    public Task Wrong_token_is_explained_in_the_window() => RunAsync(async shell =>
    {
        await FillAsync(shell.Setup!, "tbx_falsch");
        await PressAsync(shell.Setup!, Key.Enter);
        var error = Find<TextBlock>(shell.Setup!, "Error");
        Assert.True(error.IsVisible);
        Assert.StartsWith("Das Token ist falsch oder abgelaufen.", error.Text);
        Assert.True(Find<Button>(shell.Setup!, "Connect").IsEnabled);
        Assert.Null(SavedSettings);
        Assert.False(Autostart.Enabled);
    });

    [Fact]
    public Task Token_is_never_shown() => RunAsync(async shell =>
    {
        await FillAsync(shell.Setup!);
        Assert.Equal('•', Find<TextBox>(shell.Setup!, "Token").PasswordChar);
    });

    [Fact]
    public Task Closing_while_it_checks_saves_nothing() => RunAsync(async shell =>
    {
        var answer = new TaskCompletionSource();
        Api.Delay = answer.Task;
        await FillAsync(shell.Setup!);
        await ClickAsync(Find<Button>(shell.Setup!, "Connect"));
        Assert.False(Find<Button>(shell.Setup!, "Connect").IsEnabled);
        shell.Setup!.Close();
        answer.SetResult();
        await SettleAsync();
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
            await SettleAsync();
            // Sonst löst die alte Kombination beim Eintragen das Senden aus.
            Assert.Empty(Hotkeys.Registered);
            var box = Find<HotkeyBox>(shell.Setup!, "SendKey");
            box.Focus();
            await PressAsync(shell.Setup!, Key.X, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(Shortcuts.Display(Hotkey.Parse("Ctrl+Shift+X")!), box.Text);
            await PressAsync(shell.Setup!, Key.Y);
            await PressAsync(shell.Setup!, Key.Tab);
            Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), box.Hotkey);
            Assert.False(box.IsFocused);

            await ClickAsync(Find<Button>(shell.Setup!, "Connect"));
            Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), Hotkeys.Registered[HotkeyAction.Send]);
        });
        Assert.Equal(Hotkey.Parse("Ctrl+Shift+X"), SavedSettings!.Send);
        Assert.Equal(FakeToolbox.Token, Secrets.Token);
    }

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
            await SettleAsync();
            Assert.Equal(Hotkey.DefaultSend, Hotkeys.Registered[HotkeyAction.Send]);
            Assert.Null(shell.Panel);
        });
    }

    [Fact]
    public async Task Expired_token_can_be_replaced_in_the_settings()
    {
        SetUp();
        Secrets.Token = "tbx_abgelaufen";
        await RunAsync(async shell =>
        {
            shell.ShowPanel();
            await SettleAsync();
            await ClickAsync(Find<Button>(shell.Panel!, "OpenSettings"));
            await ClickAsync(Find<Button>(shell.Setup!, "Connect"));
            Assert.StartsWith("Das Token ist falsch oder abgelaufen.", Find<TextBlock>(shell.Setup!, "Error").Text);

            await TypeAsync(Find<TextBox>(shell.Setup!, "Token"), FakeToolbox.Token);
            await ClickAsync(Find<Button>(shell.Setup!, "Connect"));
            Assert.Null(shell.Setup);
        });
        Assert.Equal(FakeToolbox.Token, Secrets.Token);
    }

    [Fact]
    public async Task Sending_before_setup_opens_it() => await RunAsync(shell =>
    {
        Assert.NotNull(shell.Setup);
        Assert.Equal(
            "Die App ist noch nicht mit der Toolbox verbunden.", Find<TextBlock>(shell.Notice!, "Detail").Text);
        return Task.CompletedTask;
    }, AppCommand.Send);

    [Fact]
    public async Task Locked_secret_store_is_explained()
    {
        SetUp();
        Secrets.Broken = true;
        await RunAsync(shell =>
        {
            Assert.Equal("Der Schlüsselbund ist gesperrt.", Find<TextBlock>(shell.Setup!, "Error").Text);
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
            Assert.Contains(
                setup.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.Contains("nur, bis du die App beendest") == true);

            await FillAsync(setup);
            await ClickAsync(Find<Button>(setup, "Connect"));
            Assert.NotNull(shell.Panel);
            Assert.Null(shell.Notice);
        }, keepsSecrets: false);
    }

    [Fact]
    public Task Everything_is_big_enough() => RunAsync(shell =>
    {
        Assert.All(
            shell.Setup!.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox),
            c => Assert.True(c.Bounds.Height >= 44, c.Name));
        return Task.CompletedTask;
    });
}
