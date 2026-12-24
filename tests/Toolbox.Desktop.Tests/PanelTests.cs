using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.ViewModels;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

public sealed class PanelTests : UiTest
{
    public PanelTests() => SetUp();

    private Task PanelAsync(Func<Shell, PanelWindow, Task> test) => RunAsync(async shell =>
    {
        shell.ShowPanel();
        await SettleAsync();
        await test(shell, shell.Panel!);
    });

    private static PanelViewModel Model(Window panel) => (PanelViewModel)panel.DataContext!;

    [Fact]
    public Task Starts_without_a_window() => RunAsync(shell =>
    {
        Assert.Null(shell.Panel);
        Assert.Null(shell.Setup);
        Assert.Null(shell.Notice);
        Assert.Empty(Api.Requests);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task Shows_the_last_five_snippets()
    {
        Api.Add("docker compose up -d\n  # Kommentar", age: TimeSpan.FromMinutes(2));
        Api.Add("proxy_set_header", title: "nginx Toolbox", age: TimeSpan.FromHours(3));
        for (var i = 0; i < 5; i++)
            Api.Add($"alt {i}", age: TimeSpan.FromDays(5));
        await PanelAsync((_, panel) =>
        {
            Assert.Equal(5, Items(panel).Count);
            var items = Model(panel).Items;
            Assert.Equal(("docker compose up -d # Kommentar", "vor 2 Min."), (items[0].Text, items[0].When));
            Assert.Equal(("proxy_set_header", "nginx Toolbox, vor 3 Std."), (items[1].Text, items[1].When));
            Assert.False(Find<TextBlock>(panel, "Status").IsVisible);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Click_on_a_snippet_copies_all_of_it()
    {
        Api.Add("neu");
        var text = new string('x', 5000);
        Api.Add(text);
        await PanelAsync(async (shell, panel) =>
        {
            await ClickAsync(Items(panel)[1]);
            Assert.Equal(text, Clipboard.Text);
            Assert.Equal([false, true], Model(panel).Items.Select(i => i.IsCopied));
            Assert.Equal("In die Zwischenablage kopiert", Find<TextBlock>(shell.Notice!, "Heading").Text);
            Assert.True(panel.IsVisible);
        });
    }

    [Fact]
    public async Task Sending_shows_the_new_snippet_on_top()
    {
        Api.Add("alt");
        Clipboard.Text = "neu";
        await PanelAsync(async (shell, panel) =>
        {
            await ClickAsync(Find<Button>(panel, "Send"));
            Assert.Equal([("neu", true), ("alt", false)], Model(panel).Items.Select(i => (i.Text, i.IsCopied)));
            Assert.Equal("An die Toolbox gesendet", Find<TextBlock>(shell.Notice!, "Heading").Text);
        });
    }

    [Fact]
    public async Task Fetching_the_latest()
    {
        Api.Add("neu");
        await PanelAsync(async (_, panel) =>
        {
            Clipboard.Text = "anderes";
            await ClickAsync(Find<Button>(panel, "Latest"));
            Assert.Equal("neu", Clipboard.Text);
            Assert.True(Model(panel).Items[0].IsCopied);
        });
    }

    [Fact]
    public Task Nothing_there_yet() => PanelAsync((_, panel) =>
    {
        Assert.Equal("Noch keine Snippets.", Find<TextBlock>(panel, "Status").Text);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task List_that_cannot_be_loaded_says_why()
    {
        Api.Answer = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await PanelAsync(async (shell, panel) =>
        {
            Assert.True(Find<TextBlock>(panel, "Status").IsVisible);
            Assert.StartsWith("Das Token ist falsch oder abgelaufen.", Model(panel).Status);

            await ClickAsync(Find<Button>(panel, "Latest"));
            Assert.Equal("Nichts geholt", Find<TextBlock>(shell.Notice!, "Heading").Text);
            Assert.Equal(Color.Parse("#A3261B"), ((ISolidColorBrush)Find<Border>(shell.Notice!, "Card").Background!).Color);
            Assert.Equal("Vorher", Clipboard.Text);
        });
    }

    [Fact]
    public Task Escape_closes() => PanelAsync(async (shell, panel) =>
    {
        await PressAsync(panel, Key.Escape);
        Assert.Null(shell.Panel);
        Assert.False(panel.IsVisible);
    });

    [Fact]
    public Task Clicking_elsewhere_closes() => PanelAsync(async (shell, panel) =>
    {
        await LoseFocusAsync(panel);
        Assert.Null(shell.Panel);
        Assert.False(panel.IsVisible);

        // Derselbe Klick kann der auf das Symbol sein und soll nicht gleich wieder öffnen.
        shell.TogglePanel();
        Assert.Null(shell.Panel);
        Clock.Advance(TimeSpan.FromSeconds(1));
        shell.TogglePanel();
        Assert.NotNull(shell.Panel);
        shell.TogglePanel();
        Assert.Null(shell.Panel);
    });

    [Fact]
    public Task Works_by_keyboard() => PanelAsync(async (_, panel) =>
    {
        Clipboard.Text = "getippt";
        await PressAsync(panel, Key.Tab);
        await PressAsync(panel, Key.Enter);
        Assert.Equal("getippt", Assert.Single(Api.Snippets).Content);

        // Holen, dann das neue Snippet.
        await PressAsync(panel, Key.Tab);
        await PressAsync(panel, Key.Tab);
        Clipboard.Text = "anderes";
        await PressAsync(panel, Key.Space);
        Assert.Equal("getippt", Clipboard.Text);
    });

    [Fact]
    public async Task Everything_is_big_enough_and_has_a_name()
    {
        Api.Add("Text", title: "Titel");
        await PanelAsync((_, panel) =>
        {
            Assert.All(panel.GetVisualDescendants().OfType<Button>(), b => Assert.True(b.Bounds.Height >= 44, b.Name));
            Assert.Equal("Text", AutomationProperties.GetName(Items(panel)[0]));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task Shows_hotkeys_only_if_they_work()
    {
        Hotkeys.Taken.Add(Hotkey.DefaultSend);
        return PanelAsync((shell, panel) =>
        {
            Assert.Null(Model(panel).SendKey);
            Assert.Equal(Shortcuts.Display(Hotkey.DefaultLatest), Model(panel).LatestKey);
            Assert.Equal(
                $"{Shortcuts.Display(Hotkey.DefaultSend)}: Eine andere App benutzt es schon.",
                Find<TextBlock>(shell.Notice!, "Detail").Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task Opens_the_website() => PanelAsync(async (_, panel) =>
    {
        await ClickAsync(Find<Button>(panel, "Website"));
        Assert.Equal([FakeToolbox.Address], Opened);
    });

    [Fact]
    public Task Hotkeys_work_without_a_window() => RunAsync(async shell =>
    {
        Clipboard.Text = "per Taste";
        // Auch von einem anderen Thread.
        await Task.Run(() => Hotkeys.Press(HotkeyAction.Send));
        await SettleAsync();
        Assert.Equal("per Taste", Assert.Single(Api.Snippets).Content);
        Assert.False(shell.Notice!.ShowActivated);
        Assert.Null(shell.Panel);

        Clipboard.Text = "anderes";
        Hotkeys.Press(HotkeyAction.Latest);
        await SettleAsync();
        Assert.Equal("per Taste", Clipboard.Text);
    });

    [Theory]
    [InlineData(AppCommand.Send)]
    [InlineData(AppCommand.Latest)]
    public async Task Command_that_started_the_app_is_carried_out(AppCommand command)
    {
        Api.Add("neu");
        await RunAsync(_ => Task.CompletedTask, command);
        Assert.Equal(command == AppCommand.Send ? 2 : 1, Api.Snippets.Count);
        Assert.Equal(command == AppCommand.Send ? "Vorher" : "neu", Clipboard.Text);
    }

    [Fact]
    public Task Second_start_shows_the_window() => RunAsync(async shell =>
    {
        await shell.ExecuteAsync(AppCommand.Show);
        Assert.True(shell.Panel!.IsVisible);
    });

    [Fact]
    public Task Notice_goes_away_by_itself() => RunAsync(async shell =>
    {
        shell.ShowNotice(new Notice("Eins", null, false));
        var first = shell.Notice!;
        shell.ShowNotice(new Notice("Zwei", null, false));
        Assert.False(first.IsVisible);
        Assert.False(Find<TextBlock>(shell.Notice!, "Detail").IsVisible);
        await Task.Delay(TimeSpan.FromSeconds(4.5));
        Assert.Null(shell.Notice);
    });
}
