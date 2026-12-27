using System.Net;
using Toolbox.Client;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

public sealed class ActionsTests
{
    private readonly FakeToolbox _api = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly Actions _actions;
    private string? _latestKey = "⌃⌥V";

    public ActionsTests()
    {
        var toolbox = new ToolboxClient(Connection.CreateHttpClient(_api, FakeToolbox.Address, FakeToolbox.Token));
        _actions = new Actions(() => toolbox, _clipboard, () => _latestKey);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sends_the_clipboard_as_a_new_snippet()
    {
        _clipboard.Text = "ä\r\n😀 ";
        Assert.Equal(
            new Notice("An die Toolbox gesendet", "Auf jedem Gerät mit ⌃⌥V abrufbar", false),
            await _actions.SendAsync(Ct));
        Assert.Equal("ä\r\n😀 ", Assert.Single(_api.Snippets).Content);
        Assert.Equal("ä\r\n😀 ", _clipboard.Text);
    }

    [Fact]
    public async Task Names_no_hotkey_that_does_not_work()
    {
        _latestKey = null;
        Assert.Equal("Auf jedem Gerät abrufbar", (await _actions.SendAsync(Ct)).Detail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Sends_nothing_without_text(string? text)
    {
        _clipboard.Text = text;
        var notice = await _actions.SendAsync(Ct);
        Assert.Equal(new Notice("Nichts gesendet", "In der Zwischenablage ist kein Text.", true), notice);
        Assert.Empty(_api.Requests);
    }

    [Theory]
    [InlineData(1024 * 1024, false)]
    [InlineData(1024 * 1024 + 1, true)]
    public async Task Allows_one_MiB_of_utf8(int bytes, bool error)
    {
        _clipboard.Text = new string('ä', bytes / 2) + new string('a', bytes % 2);
        var notice = await _actions.SendAsync(Ct);
        Assert.Equal(error, notice.IsError);
        Assert.Equal(error ? 0 : 1, _api.Requests.Count);
        if (error)
            Assert.Equal("Der Text ist größer als 1 MiB.", notice.Detail);
    }

    [Fact]
    public async Task Fetches_the_whole_latest_snippet()
    {
        var text = "Zeile 1\n\tZeile 2 " + new string('x', 5000);
        _api.Add(text);
        _api.Add("älter");
        Assert.Equal(
            new Notice("In die Zwischenablage kopiert", "Zeile 1 Zeile 2 xxxxxxxxxxxxxxxxxx…", false),
            await _actions.FetchLatestAsync(Ct));
        Assert.Equal(text, _clipboard.Text);
    }

    [Fact]
    public async Task Excerpt_never_cuts_an_emoji()
    {
        _api.Add(new string('x', 33) + "👩‍👩‍👧 und mehr");
        Assert.Equal(new string('x', 33) + "👩‍👩‍👧…", (await _actions.FetchLatestAsync(Ct)).Detail);
    }

    [Fact]
    public async Task Fetches_one_snippet_by_id()
    {
        _api.Add("neu");
        var old = _api.Add("alt");
        Assert.Equal("alt", (await _actions.FetchAsync(old.Id, Ct)).Detail);
        Assert.Equal("alt", _clipboard.Text);
    }

    [Fact]
    public async Task No_snippet_yet()
    {
        Assert.Equal(new Notice("Nichts geholt", "Es gibt noch kein Snippet.", true), await _actions.FetchLatestAsync(Ct));
        Assert.Equal("Vorher", _clipboard.Text);
    }

    [Fact]
    public async Task Snippet_deleted_elsewhere()
    {
        Assert.Equal(
            new Notice("Nichts geholt", "Das Snippet gibt es nicht mehr.", true),
            await _actions.FetchAsync(Guid.NewGuid(), Ct));
        Assert.Equal("Vorher", _clipboard.Text);
    }

    [Fact]
    public async Task Switched_off_module_is_not_a_deleted_snippet()
    {
        _api.Answer = () => FakeToolbox.Problem(HttpStatusCode.NotFound);

        Assert.Equal(
            new Notice("Nichts geholt", "Auf der Toolbox läuft das Modul „snippets“ nicht.", true),
            await _actions.FetchAsync(Guid.NewGuid(), Ct));
    }

    public static readonly TheoryData<string, string> Failures = new()
    {
        { "netz", "Die Toolbox ist nicht erreichbar. Besteht eine Verbindung zum Netz?" },
        { "name", "Die Adresse der Toolbox ist nicht zu finden. Besteht eine Verbindung zum Netz?" },
        { "zertifikat", "Die Toolbox hat kein gültiges Zertifikat, deshalb wurde nichts übertragen." },
        { "zeit", "Die Toolbox antwortet nicht rechtzeitig." },
        { "proxy", "Die Toolbox ist gerade nicht erreichbar." },
        { "token", "Das Token ist abgelaufen oder widerrufen. Verbinde die App neu." },
        { "gesperrt", "Zu viele Versuche. Bitte eine Minute warten." },
        { "recht", "Snippets sind für dich nicht freigegeben, oder das Token gilt nicht für das Modul „snippets“." },
        { "modul", "Auf der Toolbox läuft das Modul „snippets“ nicht." },
        { "weiterleitung", "Statt der Toolbox antwortet eine Weiterleitung. Stimmt die Adresse?" },
        { "html", "Unerwartete Antwort (Status 200). Stimmt die Adresse der Toolbox?" },
        { "absturz", "Unerwartete Antwort (Status 500). Stimmt die Adresse der Toolbox?" },
    };

    private static HttpResponseMessage Fail(string failure) => failure switch
    {
        "netz" => throw new HttpRequestException("geheim"),
        "name" => throw new HttpRequestException(HttpRequestError.NameResolutionError, "geheim"),
        "zertifikat" => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "geheim"),
        "zeit" => throw new TaskCanceledException("geheim"),
        "proxy" => new HttpResponseMessage(HttpStatusCode.BadGateway),
        "token" => new HttpResponseMessage(HttpStatusCode.Unauthorized),
        "gesperrt" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
        "recht" => new HttpResponseMessage(HttpStatusCode.Forbidden),
        "modul" => FakeToolbox.Problem(HttpStatusCode.NotFound),
        "weiterleitung" => FakeToolbox.Redirect(),
        "html" => FakeToolbox.Html(),
        _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Failure_names_the_cause_and_keeps_the_clipboard(string failure, string detail)
    {
        _api.Answer = () => Fail(failure);
        var expired = failure == "token";
        Assert.Equal(new Notice("Nichts gesendet", detail, true, expired), await _actions.SendAsync(Ct));
        Assert.Equal(new Notice("Nichts geholt", detail, true, expired), await _actions.FetchLatestAsync(Ct));
        if (failure != "modul")
            Assert.Equal(new Notice("Nichts geholt", detail, true, expired), await _actions.FetchAsync(Guid.NewGuid(), Ct));
        Assert.Equal("Vorher", _clipboard.Text);
    }

    [Fact]
    public async Task Shows_the_reason_the_api_gives()
    {
        _api.Answer = () => FakeToolbox.Problem(HttpStatusCode.Conflict, "Bitte zuerst alte Snippets löschen.");
        Assert.Equal("Bitte zuerst alte Snippets löschen.", (await _actions.SendAsync(Ct)).Detail);
    }

    [Fact]
    public async Task Clipboard_in_use_by_another_app()
    {
        _api.Add("neu");
        _clipboard.Broken = true;
        const string detail = "Die Zwischenablage ist gerade nicht verfügbar.";
        Assert.Equal(new Notice("Nichts gesendet", detail, true), await _actions.SendAsync(Ct));
        Assert.Equal(new Notice("Nichts geholt", detail, true), await _actions.FetchLatestAsync(Ct));
    }

    [Fact]
    public async Task Not_set_up_yet()
    {
        var actions = new Actions(() => null, _clipboard, () => null);
        const string detail = "Die App ist noch nicht mit der Toolbox verbunden.";
        Assert.Equal(new Notice("Nichts gesendet", detail, true), await actions.SendAsync(Ct));
        Assert.Equal(new Notice("Nichts geholt", detail, true), await actions.FetchLatestAsync(Ct));
    }

    [Fact]
    public Task Twice_in_a_row_sends_once_at_a_time() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        var first = _actions.SendAsync(Ct);
        var second = _actions.SendAsync(Ct);
        answer.SetResult();
        Assert.Equal(await first, await second);
        Assert.Single(_api.Snippets);

        await _actions.SendAsync(Ct);
        Assert.Equal(2, _api.Snippets.Count);
    });

    [Fact]
    public Task Fetching_waits_for_a_running_send() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _clipboard.Text = "gerade gesendet";
        _api.Add("älter");
        var send = _actions.SendAsync(Ct);
        var fetch = _actions.FetchLatestAsync(Ct);
        Assert.Single(_api.Requests);
        answer.SetResult();
        await send;
        Assert.Equal("gerade gesendet", (await fetch).Detail);
    });

    [Fact]
    public Task Text_copied_while_another_one_is_sent_is_sent_too() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _clipboard.Text = "eins";
        var first = _actions.SendAsync(Ct);
        _clipboard.Text = "zwei";
        var second = _actions.SendAsync(Ct);
        var third = _actions.SendAsync(Ct);
        answer.SetResult();
        Assert.All(await Task.WhenAll(first, second, third), notice => Assert.False(notice.IsError));
        Assert.Equal(["zwei", "eins"], _api.Snippets.Select(s => s.Content));
    });

    [Fact]
    public Task Sending_during_a_fetch_sends_what_was_copied_then() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("von der Toolbox");
        _clipboard.Text = "meins";
        var fetch = _actions.FetchLatestAsync(Ct);
        var send = _actions.SendAsync(Ct);
        answer.SetResult();
        await fetch;
        Assert.False((await send).IsError);
        Assert.Equal("meins", _api.Snippets[0].Content);
    });

    [Theory]
    [InlineData("gerade kopiert", false)]
    [InlineData(null, false)]
    [InlineData("gerade kopiert", true)]
    [InlineData(null, true)]
    public Task Fetching_never_overwrites_what_was_copied_meanwhile(string? copied, bool counts) => UiThread.RunAsync(async () =>
    {
        _clipboard.Counts = counts;
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        var id = _api.Add("von der Toolbox").Id;
        const string detail = "Die Zwischenablage hat sich inzwischen geändert und bleibt, wie sie ist.";
        foreach (var fetch in new[] { _actions.FetchLatestAsync, ct => _actions.FetchAsync(id, ct) })
        {
            _api.Delay = (answer = new TaskCompletionSource()).Task;
            _clipboard.Text = "Vorher";
            var running = fetch(Ct);
            _clipboard.Text = copied;
            answer.SetResult();
            Assert.Equal(new Notice("Nichts geholt", detail, true), await running);
            Assert.Equal(copied, _clipboard.Text);
        }
    });

    [Fact]
    public Task Counting_system_notices_an_image_replaced_by_a_file_without_reading() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("von der Toolbox");
        (_clipboard.Counts, _clipboard.Text) = (true, null);
        var fetch = _actions.FetchLatestAsync(Ct);
        _clipboard.Text = null;
        answer.SetResult();
        Assert.StartsWith("Die Zwischenablage hat sich inzwischen geändert", (await fetch).Detail);

        Assert.False((await _actions.FetchLatestAsync(Ct)).IsError);
        Assert.Equal("von der Toolbox", _clipboard.Text);
        Assert.Equal(0, _clipboard.Reads);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fetching_the_same_again_and_again_asks_once(bool counts) => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("neu");
        _clipboard.Counts = counts;
        var running = Enumerable.Range(0, 20).Select(_ => _actions.FetchLatestAsync(Ct)).ToList();
        answer.SetResult();
        Assert.All(await Task.WhenAll(running), notice => Assert.False(notice.IsError));
        Assert.Single(_api.Requests);

        await _actions.FetchLatestAsync(Ct);
        Assert.Equal(2, _api.Requests.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fetching_again_after_copying_something_else_replaces_that(bool counts) => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("neu");
        _clipboard.Counts = counts;
        var first = _actions.FetchLatestAsync(Ct);
        _clipboard.Text = "gerade kopiert";
        var second = _actions.FetchLatestAsync(Ct);
        answer.SetResult();
        Assert.True((await first).IsError);
        Assert.False((await second).IsError);
        Assert.Equal("neu", _clipboard.Text);
    });

    [Fact]
    public Task Fetching_after_sending_does_not_join_a_fetch_from_before() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("älter");
        _clipboard.Text = "meins";
        var running = new[] { _actions.FetchLatestAsync(Ct), _actions.SendAsync(Ct), _actions.FetchLatestAsync(Ct) };
        answer.SetResult();
        Assert.All(await Task.WhenAll(running), notice => Assert.False(notice.IsError));
        Assert.Equal("meins", _clipboard.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fetching_right_after_sending_waits_even_while_the_clipboard_is_read(bool fetchRunning) => UiThread.RunAsync(async () =>
    {
        var (answer, read) = (new TaskCompletionSource(), new TaskCompletionSource());
        (_clipboard.Counts, _clipboard.Text) = (true, "meins");
        _api.Add("älter");
        _api.Delay = answer.Task;
        var before = fetchRunning ? _actions.FetchLatestAsync(Ct) : null;
        _clipboard.ReadDelay = read.Task;
        var send = _actions.SendAsync(Ct);
        var fetch = _actions.FetchLatestAsync(Ct);
        answer.SetResult();
        if (before is not null)
            await before;
        read.SetResult();
        Assert.False((await send).IsError);
        Assert.Equal("meins", (await fetch).Detail);
        Assert.Equal("meins", _clipboard.Text);
    });

    [Fact]
    public Task Sending_right_after_fetching_keeps_the_order_while_the_clipboard_is_read() => UiThread.RunAsync(async () =>
    {
        var read = new TaskCompletionSource();
        (_clipboard.Text, _clipboard.ReadDelay) = ("meins", read.Task);
        _api.Add("von der Toolbox");
        var fetch = _actions.FetchLatestAsync(Ct);
        _clipboard.ReadDelay = Task.CompletedTask;
        var send = _actions.SendAsync(Ct);
        read.SetResult();
        Assert.Equal("von der Toolbox", (await fetch).Detail);
        await send;
        Assert.Equal("meins", _api.Snippets[0].Content);
    });

    [Fact]
    public Task Fetching_after_sending_does_not_join_a_fetch_that_was_still_reading() => UiThread.RunAsync(async () =>
    {
        var read = new TaskCompletionSource();
        (_clipboard.Text, _clipboard.ReadDelay) = ("meins", read.Task);
        _api.Add("älter");
        var before = _actions.FetchLatestAsync(Ct);
        _clipboard.ReadDelay = Task.CompletedTask;
        var send = _actions.SendAsync(Ct);
        var after = _actions.FetchLatestAsync(Ct);
        read.SetResult();
        Assert.Equal("älter", (await before).Detail);
        await send;
        Assert.Equal("meins", (await after).Detail);
    });

    [Fact]
    public async Task Action_that_does_nothing_gives_its_turn_back()
    {
        _api.Add("neu");
        _clipboard.Text = null;
        Assert.True((await _actions.SendAsync(Ct)).IsError);
        _clipboard.Broken = true;
        Assert.True((await _actions.SendAsync(Ct)).IsError);
        Assert.True((await _actions.FetchLatestAsync(Ct)).IsError);
        _clipboard.Broken = false;
        Assert.Equal("neu", (await _actions.FetchLatestAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct)).Detail);
    }

    [Fact]
    public Task Fetching_the_latest_after_another_snippet_leaves_the_latest() => UiThread.RunAsync(async () =>
    {
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        _api.Add("neu");
        var old = _api.Add("alt");
        var running = new[]
        {
            _actions.FetchLatestAsync(Ct), _actions.FetchAsync(old.Id, Ct), _actions.FetchLatestAsync(Ct),
        };
        answer.SetResult();
        await Task.WhenAll(running);
        Assert.Equal("neu", _clipboard.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Two_fetches_in_a_row_do_not_block_each_other(bool counts) => UiThread.RunAsync(async () =>
    {
        _clipboard.Counts = counts;
        var answer = new TaskCompletionSource();
        _api.Delay = answer.Task;
        var (first, second) = (_api.Add("eins"), _api.Add("zwei"));
        var running = new[] { _actions.FetchAsync(first.Id, Ct), _actions.FetchAsync(second.Id, Ct) };
        answer.SetResult();
        Assert.All(await Task.WhenAll(running), notice => Assert.False(notice.IsError));
        Assert.Equal("zwei", _clipboard.Text);
    });

    [Fact]
    public Task Cancelling_is_not_an_error() => UiThread.RunAsync(async () =>
    {
        _api.Delay = new TaskCompletionSource().Task;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var send = _actions.SendAsync(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
    });
}
