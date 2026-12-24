using System.Net;
using Avalonia;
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
        // Geladen ist, wenn die Liste oder an ihrer Stelle ein Satz dasteht.
        await UntilAsync(() => Model(shell.Panel!).Status != "Wird geladen …"
            && Items(shell.Panel!).Count == Model(shell.Panel!).Items.Count);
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
            Click(Items(panel)[1]);
            await UntilAsync(() => Model(panel).Items[1].IsCopied);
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
            Click(Find<Button>(panel, "Send"));
            await UntilAsync(() => Model(panel).Items.Any(i => i.IsCopied));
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
            Click(Find<Button>(panel, "Latest"));
            await UntilAsync(() => Model(panel).Items[0].IsCopied);
            Assert.Equal("neu", Clipboard.Text);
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
            Assert.StartsWith("Das Token ist abgelaufen oder widerrufen.", Model(panel).Status);

            Click(Find<Button>(panel, "Latest"));
            await UntilAsync(() => shell.Notice is not null);
            Assert.Equal("Nichts geholt", Find<TextBlock>(shell.Notice!, "Heading").Text);
            Assert.Equal(Color.Parse("#A3261B"), ((ISolidColorBrush)Find<Border>(shell.Notice!, "Card").Background!).Color);
            Assert.Equal("Vorher", Clipboard.Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expired_token_leads_to_connecting_again(bool fromNotice)
    {
        Secrets.Token = "https://toolbox.test/ tbx_abgelaufen";
        await PanelAsync(async (shell, panel) =>
        {
            if (fromNotice)
            {
                await shell.ExecuteAsync(AppCommand.Latest);
                Click(Find<Button>(shell.Notice!, "Reconnect"));
                await UntilAsync(() => shell.Notice is null);
            }
            else
            {
                Click(Find<Button>(panel, "Reconnect"));
            }
            await UntilAsync(() => shell.Setup is not null);
            var setup = shell.Setup!;
            Assert.StartsWith("Das Token ist abgelaufen oder widerrufen.", Find<TextBlock>(setup, "Error").Text);
            Assert.Equal("https://toolbox.test", Find<TextBox>(setup, "Address").Text);
            Assert.True(Find<Button>(setup, "SignIn").IsDefault);

            Click(Find<Button>(setup, "SignIn"));
            await UntilAsync(() => Browser.Opened.Count == 1);
            await Browser.AnswerAsync();
            await UntilAsync(() => shell.Panel is not null && shell.Setup is null);
        });
        Assert.Equal(FakeToolbox.Secret, Secrets.Token);
    }

    [Fact]
    public Task Other_problems_do_not_ask_to_connect_again() => PanelAsync(async (shell, panel) =>
    {
        Assert.False(Find<Button>(panel, "Reconnect").IsVisible);
        Api.Answer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        await shell.ExecuteAsync(AppCommand.Latest);
        Assert.True(Find<TextBlock>(shell.Notice!, "Detail").IsVisible);
        Assert.False(Find<Button>(shell.Notice!, "Reconnect").IsVisible);
    });

    [Fact]
    public Task Opens_at_the_icon() => RunAsync(shell =>
    {
        shell.TrayArea = () => new PixelRect(600, 0, 40, 30);
        shell.ShowPanel();
        var panel = shell.Panel!;
        Assert.Equal(620, panel.Position.X + panel.VisibleBounds.Center.X, tolerance: 1);
        Assert.Equal(30 + 12, panel.Position.Y + panel.VisibleBounds.Y, tolerance: 1);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Escape_closes() => PanelAsync(async (shell, panel) =>
    {
        Press(panel, Key.Escape);
        await UntilAsync(() => shell.Panel is null);
        Assert.False(panel.IsVisible);
    });

    [Fact]
    public Task Clicking_elsewhere_closes() => PanelAsync(async (shell, panel) =>
    {
        // Ohne Bildschirm meldet nur das Verstecken, dass der Fokus weg ist.
        panel.Hide();
        await UntilAsync(() => shell.Panel is null);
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
        Press(panel, Key.Tab);
        Press(panel, Key.Enter);
        await UntilAsync(() => Items(panel).Count == 1);
        Assert.Equal("getippt", Assert.Single(Api.Snippets).Content);

        // Holen, dann das neue Snippet.
        Press(panel, Key.Tab);
        Press(panel, Key.Tab);
        Clipboard.Text = "anderes";
        Press(panel, Key.Space);
        await UntilAsync(() => Clipboard.Text == "getippt");
    });

    [Fact]
    public async Task Everything_is_big_enough_and_has_a_name()
    {
        Api.Add("Text", title: "Titel");
        await PanelAsync((_, panel) =>
        {
            Assert.All(panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible), b => Assert.True(b.Bounds.Height >= 44, b.Name));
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
        Click(Find<Button>(panel, "Website"));
        await UntilAsync(() => Browser.Opened.Count > 0);
        Assert.Equal([FakeToolbox.Address], Browser.Opened);
    });

    [Fact]
    public Task Hotkeys_work_without_a_window() => RunAsync(async shell =>
    {
        Clipboard.Text = "per Taste";
        // Auch von einem anderen Thread.
        await Task.Run(() => Hotkeys.Press(HotkeyAction.Send));
        await UntilAsync(() => shell.Notice is not null);
        Assert.Equal("per Taste", Assert.Single(Api.Snippets).Content);
        Assert.False(shell.Notice!.ShowActivated);
        Assert.Null(shell.Panel);

        Clipboard.Text = "anderes";
        Hotkeys.Press(HotkeyAction.Latest);
        await UntilAsync(() => Clipboard.Text == "per Taste");
    });

    [Theory]
    [InlineData(AppCommand.Send)]
    [InlineData(AppCommand.Latest)]
    public async Task Command_that_started_the_app_is_carried_out(AppCommand command)
    {
        Api.Add("neu");
        await RunAsync(shell => UntilAsync(() => shell.Notice is not null), command);
        Assert.Equal(command == AppCommand.Send ? 2 : 1, Api.Snippets.Count);
        Assert.Equal(command == AppCommand.Send ? "Vorher" : "neu", Clipboard.Text);
    }

    [Fact]
    public async Task Further_starts_are_heard_while_the_first_command_runs()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = answer.Task;
        await RunAsync(shell =>
        {
            Assert.True(Listening);
            Assert.Null(shell.Notice);
            answer.SetResult();
            return Task.CompletedTask;
        }, AppCommand.Send);
        Assert.Single(Api.Snippets);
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
        Assert.False(Find<Button>(shell.Notice!, "Dismiss").IsVisible);
        await UntilAsync(() => shell.Notice is null);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Important_notice_stays_until_dismissed(bool byKey) => RunAsync(async shell =>
    {
        shell.ShowNotice(new Notice("Wichtig", null, false, Stays: true));
        shell.ShowNotice(new Notice("Auch wichtig", null, true, Stays: true));
        // Ein anderer Hinweis verdrängt sie nur für kurze Zeit.
        shell.ShowNotice(new Notice("Kurz", null, false));
        Assert.Equal("Kurz", Heading());
        await UntilAsync(() => shell.Notice is not null && Heading() == "Wichtig");
        // Länger, als jeder andere Hinweis bleibt.
        var shown = shell.Notice!;
        await Task.Delay(TimeSpan.FromSeconds(9), TestContext.Current.CancellationToken);
        Assert.Same(shown, shell.Notice);
        Assert.True(Find<Button>(shown, "Dismiss").Bounds.Height >= 44);

        Dismiss();
        await UntilAsync(() => shell.Notice is not null && Heading() == "Auch wichtig");
        Dismiss();
        await UntilAsync(() => shell.Notice is null);

        string? Heading() => Find<TextBlock>(shell.Notice!, "Heading").Text;

        void Dismiss()
        {
            if (byKey)
                Press(shell.Notice!, Key.Escape);
            else
                Click(Find<Button>(shell.Notice!, "Dismiss"));
        }
    });
}
