using System.Globalization;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Wie der Kern die Liste holt, sich merkt und ohne Netz weiterarbeitet.</summary>
public sealed class CatalogSourceTests : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly Logs _logs = new();
    private readonly List<IDisposable> _open = [];
    private FakeCatalog _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => Path.Combine(_temp, "module");

    private string Remembered => Path.Combine(Root, ".katalog", "liste.json");

    public async ValueTask InitializeAsync()
    {
        _server = await FakeCatalog.StartAsync();
        _server.Offer("wetter", "1.0.0", TestPackages.Zip(_temp, "wetter"));
    }

    public async ValueTask DisposeAsync()
    {
        _open.ForEach(item => item.Dispose());
        await _server.DisposeAsync();
        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task Source_error_is_explained_in_both_languages()
    {
        var source = Create();
        _server.Answer = http => Bad(http, "404");
        await source.RefreshAsync(Ct);

        Assert.Equal("There is no toolbox.json there.", source.State.Error!.In(CultureInfo.GetCultureInfo("en")));
        Assert.Equal("Dort liegt keine toolbox.json.", source.State.Error.In(CultureInfo.GetCultureInfo("de")));
    }

    [Fact]
    public async Task List_survives_a_restart_without_network()
    {
        var source = Create();
        Assert.Equal(new CatalogState(null, null, null), source.State);
        await source.RefreshAsync(Ct);
        Assert.Equal("wetter", Assert.Single(source.State.Index!.Modules).Id);
        Assert.Null(source.State.Error);
        var fetched = source.State.FetchedAt;
        Assert.Equal(_clock.GetUtcNow(), fetched);

        await _server.DisposeAsync();
        _clock.Advance(TimeSpan.FromHours(3));
        var again = Create();
        Assert.Equal("wetter", Assert.Single(again.State.Index!.Modules).Id);
        Assert.Equal(fetched, again.State.FetchedAt);
        Assert.Null(again.State.Error);

        await again.RefreshAsync(Ct);
        Assert.Equal("wetter", Assert.Single(again.State.Index!.Modules).Id);
        Assert.Equal(fetched, again.State.FetchedAt);
        Assert.Contains("localhost", again.State.Error?.ToString());
    }

    [Fact]
    public async Task Unchanged_list_is_confirmed_by_etag()
    {
        var source = Create();
        await source.RefreshAsync(Ct);
        Assert.DoesNotContain(_server.Requests, request => request.Headers.IfNoneMatch.Count > 0);

        _clock.Advance(TimeSpan.FromHours(1));
        var again = Create();
        await again.RefreshAsync(Ct);
        Assert.Equal(1, _server.Requests.Count(request => request.Path == "/liste" && request.Headers.IfNoneMatch.Count == 1));
        Assert.Equal(_clock.GetUtcNow(), again.State.FetchedAt);
        Assert.Single(again.State.Index!.Modules);
        // Auch die Bestätigung ist nach einem Neustart noch bekannt.
        Assert.Equal(_clock.GetUtcNow(), Create().State.FetchedAt);

        _server.Offer("ping", "1.0.0", TestPackages.Zip(_temp, "ping"));
        await again.RefreshAsync(Ct);
        Assert.Equal(["wetter", "ping"], again.State.Index!.Modules.Select(module => module.Id));
    }

    [Theory]
    [InlineData("404", "Dort liegt keine toolbox.json")]
    [InlineData("500", "500")]
    [InlineData("html", "JSON")]
    [InlineData("half", "brach ab")]
    [InlineData("large", "größer als 1 MB")]
    [InlineData("slow", "20 Sekunden")]
    [InlineData("http", "https")]
    [InlineData("304", "304")]
    [InlineData("newer", "neuere Toolbox")]
    public async Task Failure_keeps_the_last_list(string what, string reason)
    {
        // Erst ganz ohne gemerkte Liste, dann mit.
        foreach (var known in (bool[])[false, true])
        {
            var source = Create();
            _server.Answer = null;
            if (known)
                await source.RefreshAsync(Ct);
            var before = source.State;
            _clock.Advance(TimeSpan.FromHours(1));
            _server.Answer = http => Bad(http, what);
            // 304 stimmt nur dann nicht, wenn der Kern gar nicht danach gefragt hat.
            if (known && what == "304")
                continue;
            await source.RefreshAsync(Ct);

            Assert.Matches(reason, source.State.Error?.ToString());
            Assert.DoesNotContain("geheim", source.State.Error?.ToString());
            Assert.Equal(before.FetchedAt, source.State.FetchedAt);
            Assert.Same(before.Index, source.State.Index);
            Assert.Equal(before.FetchedAt, Create().State.FetchedAt);

            // Danach geht es wieder, auch mit derselben Liste.
            _server.Answer = null;
            await source.RefreshAsync(Ct);
            Assert.Null(source.State.Error);
            Assert.Single(source.State.Index!.Modules);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("kein JSON")]
    [InlineData("""{"address":"ADRESSE","fetchedAt":"2026-01-01T00:00:00Z","etag":"\"x\"","content":"kein JSON"}""")]
    [InlineData("""{"address":"ADRESSE"}""")]
    [InlineData("null")]
    public async Task Damaged_file_is_ignored(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Remembered)!);
        await File.WriteAllTextAsync(Remembered, content.Replace("ADRESSE", _server.Address.ToString()), Ct);
        var source = Create();
        Assert.Equal(new CatalogState(null, null, null), source.State);
        await source.RefreshAsync(Ct);
        Assert.Single(source.State.Index!.Modules);
        Assert.DoesNotContain(_server.Requests, request => request.Headers.IfNoneMatch.Count > 0);
    }

    [Fact]
    public async Task Another_address_does_not_inherit_the_list()
    {
        await Create().RefreshAsync(Ct);
        Assert.Null(Create(new Uri("https://example.com/toolbox.json")).State.Index);
        Assert.NotNull(Create().State.Index);
    }

    [Fact]
    public async Task Read_only_folder_does_not_matter()
    {
        // Wo der Ordner hinsoll, liegt eine Datei: Das scheitert auch als root.
        Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(Path.GetDirectoryName(Remembered)!, "", Ct);
        var source = Create();
        await source.RefreshAsync(Ct);
        Assert.Single(source.State.Index!.Modules);
        Assert.Null(source.State.Error);
        Assert.Contains(_logs.Messages, message => message.Contains("cannot be remembered"));
    }

    [Fact]
    public async Task Two_refreshes_ask_once()
    {
        var release = new TaskCompletionSource();
        _server.Answer = async http =>
        {
            await release.Task;
            await http.Response.WriteAsync("""{"format":1,"modules":[]}""");
        };
        var source = Create();
        var both = Task.WhenAll(source.RefreshAsync(Ct), source.RefreshAsync(Ct));
        // Wer nicht mehr wartet, bricht die Abfrage der anderen nicht ab.
        using var stop = new CancellationTokenSource();
        var third = source.RefreshAsync(stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        release.SetResult();
        await both;
        Assert.Equal(1, _server.ListRequests);
        Assert.NotNull(source.State.Index);
    }

    [Fact]
    public async Task Request_says_nothing_about_the_server()
    {
        var source = Create();
        await source.RefreshAsync(Ct);
        await source.RefreshAsync(Ct);
        Assert.All(_server.Requests, request =>
        {
            Assert.Empty(request.Headers.Keys.Except(["Host", "User-Agent", "If-None-Match"]));
            Assert.Equal("Toolbox", request.Headers.UserAgent);
        });
    }

    [Fact]
    public async Task Disabled_catalog_asks_nobody()
    {
        var source = Create((Uri?)null);
        Assert.False(source.Enabled);
        await source.RefreshAsync(Ct);
        Assert.Equal(new CatalogState(null, null, null), source.State);
        Assert.Empty(_server.Requests);
        Assert.False(Directory.Exists(Root));
    }

    [Theory]
    [InlineData(null, CatalogSource.DefaultAddress)]
    [InlineData("", CatalogSource.DefaultAddress)]
    [InlineData("True", CatalogSource.DefaultAddress)]
    [InlineData("False", null)]
    [InlineData("https://example.com/toolbox.json", "https://example.com/toolbox.json")]
    public void Setting_chooses_the_address(string? setting, string? address)
        => Assert.Equal(address, CatalogSource.ParseAddress(setting)?.ToString());

    [Theory]
    [InlineData("nein")]
    [InlineData("http://example.com/toolbox.json")]
    [InlineData("example.com/toolbox.json")]
    [InlineData("https://berta:geheim@example.com/toolbox.json")]
    public void Unclear_setting_stops_the_start(string setting)
        => Assert.Contains("Modules:Catalog", Assert.Throws<InvalidOperationException>(() => CatalogSource.ParseAddress(setting)).Message);

    [Fact]
    public async Task First_question_comes_at_once_then_daily()
    {
        var source = Create();
        using var refresh = new CatalogRefresh(source, _clock);
        await refresh.StartAsync(Ct);
        await Asked(1);
        Assert.NotNull(source.State.Index);
        await Quiet(TimeSpan.FromHours(23.9), 1);
        await Quiet(TimeSpan.FromHours(0.2), 2);
        await refresh.StopAsync(Ct);
    }

    [Fact]
    public async Task After_a_restart_it_waits_until_a_day_is_over()
    {
        await Create().RefreshAsync(Ct);
        _clock.Advance(TimeSpan.FromHours(20));
        var source = Create();
        using (var refresh = new CatalogRefresh(source, _clock))
        {
            await refresh.StartAsync(Ct);
            await Quiet(TimeSpan.FromHours(3.9), 1);
            await Quiet(TimeSpan.FromHours(0.2), 2);
            await refresh.StopAsync(Ct);
        }

        // Längst fällig: Trotzdem hat erst der Start Vorrang.
        _clock.Advance(TimeSpan.FromDays(5));
        using var late = new CatalogRefresh(Create(), _clock);
        await late.StartAsync(Ct);
        await Quiet(TimeSpan.FromMinutes(1.9), 2);
        await Quiet(TimeSpan.FromMinutes(0.2), 3);
        await late.StopAsync(Ct);
    }

    [Fact]
    public async Task After_a_failure_it_asks_again_in_an_hour_and_logs_once()
    {
        _server.Answer = http => Bad(http, "500");
        var source = Create();
        using var refresh = new CatalogRefresh(source, _clock);
        await refresh.StartAsync(Ct);
        await Asked(1);
        await Quiet(TimeSpan.FromMinutes(59), 1);
        await Quiet(TimeSpan.FromMinutes(2), 2);
        Assert.Single(_logs.Messages, message => message.Contains("500"));
        _server.Answer = http => Bad(http, "404");
        await Quiet(TimeSpan.FromMinutes(61), 3);
        Assert.Single(_logs.Messages, message => message.Contains("404") || message.Contains("no toolbox.json"));
        _server.Answer = null;
        await Quiet(TimeSpan.FromMinutes(61), 4);
        await Quiet(TimeSpan.FromHours(23), 4);
        await refresh.StopAsync(Ct);
    }

    [Fact]
    public async Task Error_after_asking_by_hand_is_retried_within_the_hour()
    {
        var source = Create();
        using var refresh = new CatalogRefresh(source, _clock);
        await refresh.StartAsync(Ct);
        await Asked(1);
        await Quiet(TimeSpan.FromMinutes(30), 1);
        _server.Answer = http => Bad(http, "500");
        await source.RefreshAsync(Ct);
        await Quiet(TimeSpan.FromMinutes(31), 2);
        await Quiet(TimeSpan.FromMinutes(30), 3);
        await refresh.StopAsync(Ct);
    }

    [Fact]
    public async Task Clock_that_was_wrong_does_not_stop_the_questions()
    {
        await Create().RefreshAsync(Ct);
        var back = new FakeTimeProvider(_clock.GetUtcNow().AddYears(-1));
        using var refresh = new CatalogRefresh(Create(clock: back), back);
        await refresh.StartAsync(Ct);
        await Quiet(TimeSpan.FromMinutes(3), 2, back);
        await refresh.StopAsync(Ct);
    }

    [Fact]
    public async Task Start_does_not_wait_for_the_catalog()
    {
        _server.Answer = http => Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        await using var factory = new ToolboxFactory(["snippets"])
        {
            ReplaceServices = services => services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System)),
        };
        _server.Use(factory);
        var client = await factory.CreateSessionClient("anna");
        await Asked(1);
        Assert.True((await client.GetAsync("/health", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).IsSuccessStatusCode);
        Assert.True((await client.GetAsync("/api/snippets", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).IsSuccessStatusCode);
    }

    private CatalogSource Create() => Create(_server.Address);

    private CatalogSource Create(FakeTimeProvider clock) => Create(_server.Address, clock);

    private CatalogSource Create(Uri? address, FakeTimeProvider? clock = null)
    {
        var http = FakeCatalog.CreateDownload(clock ?? _clock);
        var source = new CatalogSource(
            address, new ModuleStorage(Root, _temp, new Protection(false, false, false), false), http, clock ?? _clock,
            _logs.CreateLogger<CatalogSource>());
        _open.Add(source);
        _open.Add(http);
        return source;
    }

    private Task Bad(HttpContext http, string what)
    {
        switch (what)
        {
            case "404" or "500" or "304":
                http.Response.StatusCode = int.Parse(what);
                return what == "304" ? Task.CompletedTask : http.Response.WriteAsync("geheim", Ct);
            case "html":
                return http.Response.WriteAsync("<title>geheim</title>", Ct);
            case "half":
                http.Response.ContentLength = 100;
                return http.Response.WriteAsync("""{"format":1,"mod""", Ct).ContinueWith(_ => http.Abort(), TaskScheduler.Default);
            case "large":
                return http.Response.WriteAsync(new string(' ', CatalogIndex.MaxBytes + 1), Ct);
            case "newer":
                return http.Response.WriteAsync("""{"format":2}""", Ct);
            case "http":
                http.Response.StatusCode = 302;
                http.Response.Headers.Location = "http://example.com/toolbox.json?geheim";
                return Task.CompletedTask;
            default:
                return Drip();
        }

        async Task Drip()
        {
            // Tröpfelt so, dass die Verbindung nie still ist.
            for (var i = 0; i < 25 && !http.RequestAborted.IsCancellationRequested; i++)
            {
                await http.Response.WriteAsync(" ", Ct);
                await http.Response.Body.FlushAsync(Ct);
                _clock.Advance(TimeSpan.FromSeconds(1));
            }
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private async Task Asked(int times)
    {
        for (var i = 0; i < 500 && _server.ListRequests < times; i++)
            await Task.Delay(10, Ct);
        Assert.Equal(times, _server.ListRequests);
    }

    /// <summary>Stellt die Uhr vor. Danach darf genau so oft gefragt worden sein.</summary>
    private async Task Quiet(TimeSpan time, int times, FakeTimeProvider? clock = null)
    {
        // Mitten in einer Abfrage liefe sonst deren Zeit ab. Danach braucht der Dienst einen Moment, bis er wieder wartet.
        await Task.WhenAll(_open.OfType<CatalogSource>().Select(source => source.Running));
        await Task.Delay(100, Ct);
        (clock ?? _clock).Advance(time);
        await Task.Delay(100, Ct);
        await Asked(times);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger<T> CreateLogger<T>() => LoggerFactory.Create(logging => logging.AddProvider(this)).CreateLogger<T>();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
