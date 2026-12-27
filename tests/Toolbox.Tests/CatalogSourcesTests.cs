using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Adressen eintragen und entfernen, und wie der Kern mehrere Quellen fragt.</summary>
public sealed class CatalogSourcesTests : IAsyncLifetime
{
    private static readonly JobOwner Anna = new("anna", Guid.NewGuid());

    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly FakeInternet _internet = new();
    private readonly Logs _logs = new();
    private readonly List<IDisposable> _open = [];
    private FakeCatalog _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => Path.Combine(_temp, "module", ".katalog");

    private string File_ => Path.Combine(Folder, "quellen.json");

    public async ValueTask InitializeAsync()
    {
        _server = await FakeCatalog.StartAsync();
        _server.Offer("snippets", "1.0.0", TestPackages.Zip(_temp, "snippets"));
        _server.Offer("wetter", "1.0.0", TestPackages.Zip(_temp, "wetter"), repository: "berta/wetter");
    }

    public async ValueTask DisposeAsync()
    {
        _open.ForEach(item => item.Dispose());
        await _server.DisposeAsync();
        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task Address_is_saved_only_after_it_answered()
    {
        var sources = Create();
        var address = _server.Repository("berta/wetter");
        _server.RepositoryAnswers["berta/wetter"] = http =>
        {
            http.Response.StatusCode = 404;
            return http.Response.WriteAsync("geheim", Ct);
        };
        var refused = await Refused(sources, address);
        Assert.Equal((400, "Dort liegt keine toolbox.json."), (refused.Status, refused.Message));
        Assert.Empty(sources.Addresses);
        Assert.False(Directory.Exists(Folder));

        _server.RepositoryAnswers.Clear();
        var added = await sources.AddAsync(address + ".git/", Anna, Ct);
        Assert.Equal("wetter", Assert.Single(added.State.Index!.Modules).Id);
        Assert.Equal(new PackageOrigin(PackageSource.Community, address), added.Origin);
        Assert.Equal([address], sources.Addresses);
        Assert.Equal([null, address], sources.Active.Select(source => source.Origin.Address));
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
    }

    [Fact]
    public async Task Refused_addresses()
    {
        var off = Create(allow: false);
        var refused = await Refused(off, _server.Repository("berta/wetter"));
        Assert.Equal(403, refused.Status);
        Assert.Contains("Modules__AllowCommunity=true", refused.Message);

        var sources = Create();
        Assert.Equal(400, (await Refused(sources, "http://example.com/x")).Status);
        await sources.AddAsync(_server.Repository("berta/wetter"), Anna, Ct);
        refused = await Refused(sources, _server.Repository("berta/wetter").Replace("https://localhost", "HTTPS://LocalHost") + ".git");
        Assert.Equal((409, "Diese Adresse ist schon eingetragen."), (refused.Status, refused.Message));
        // Groß und klein sind im Pfad zweierlei.
        for (var i = 1; i < 20; i++)
            await sources.AddAsync(_server.Repository(i == 1 ? "berta/Wetter" : $"berta/m{i}"), Anna, Ct);
        refused = await Refused(sources, _server.Repository("berta/zuviel"));
        Assert.Equal((409, "Mehr als 20 Adressen gehen nicht."), (refused.Status, refused.Message));
        Assert.Equal(0, _server.RequestsOf("berta/zuviel"));
        Assert.Equal(20, sources.Addresses.Count);
    }

    [Fact]
    public async Task Two_admins_adding_the_same_address_get_one()
    {
        var sources = Create();
        var address = _server.Repository("berta/wetter");
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            try
            {
                await sources.AddAsync(address, Anna, Ct);
                return 200;
            }
            catch (RejectedException ex)
            {
                return ex.Status;
            }
        }));
        Assert.Equal([200, 409, 409, 409, 409], results.Order());
        Assert.Equal([address], sources.Addresses);
        Assert.Equal([address], Create().Addresses);
    }

    [Fact]
    public async Task Sources_survive_a_restart_without_a_connection()
    {
        var address = _server.Repository("berta/wetter");
        await Create().AddAsync(address, Anna, Ct);
        await _server.DisposeAsync();

        var again = Create();
        Assert.Equal([address], again.Addresses);
        var source = again.Active.Single(source => source.Origin.Address == address);
        Assert.Equal("wetter", Assert.Single(source.State.Index!.Modules).Id);
        await again.RefreshAsync(Ct);
        Assert.NotNull(source.State.Error);
        Assert.Single(source.State.Index!.Modules);
    }

    [Fact]
    public async Task Slow_source_does_not_hold_up_the_others()
    {
        var sources = Create();
        await sources.AddAsync(_server.Repository("berta/wetter"), Anna, Ct);
        var release = new TaskCompletionSource();
        _server.RepositoryAnswers["berta/wetter"] = http => release.Task.WaitAsync(http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        var all = sources.RefreshAsync(Ct);
        await sources.Toolbox!.Running.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.NotNull(sources.Toolbox.State.Index);
        Assert.False(all.IsCompleted);
        release.SetResult();
        await all;

        // Dasselbe bei der täglichen Frage: Der Katalog kommt wieder dran, während die andere noch hängt.
        var hung = new TaskCompletionSource();
        _server.RepositoryAnswers["berta/wetter"] = http => hung.Task;
        using var refresh = new CatalogRefresh(() => sources.Active, _clock);
        await refresh.StartAsync(Ct);
        var before = _server.ListRequests;
        for (var i = 0; i < 300 && _server.ListRequests == before; i++)
        {
            _clock.Advance(TimeSpan.FromHours(1));
            await Task.Delay(10, Ct);
        }
        Assert.True(_server.ListRequests > before);
        hung.SetResult();
        await refresh.StopAsync(Ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removed_source_leaves_nothing_behind(bool whileAsking)
    {
        var sources = Create();
        var address = _server.Repository("berta/wetter");
        var source = await sources.AddAsync(address, Anna, Ct);
        var asked = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        if (whileAsking)
        {
            _server.RepositoryAnswers["berta/wetter"] = async http =>
            {
                asked.SetResult();
                await release.Task;
                await http.Response.WriteAsync("""{"format":1,"modules":[]}""", CancellationToken.None);
            };
            _ = source.RefreshAsync(Ct);
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }
        CatalogSource? told = null;
        sources.Removed += gone => told = gone;

        sources.Remove(address, Anna);

        release.TrySetResult();
        await source.Running.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Same(source, told);
        Assert.Empty(sources.Addresses);
        Assert.Equal(["quellen.json"], Directory.GetFiles(Folder).Select(Path.GetFileName));
        Assert.Empty(Create().Addresses);
        Assert.Equal(404, Assert.Throws<RejectedException>(() => sources.Remove(address, Anna)).Status);
        // Wieder eintragen geht.
        _server.RepositoryAnswers.Clear();
        await sources.AddAsync(address, Anna, Ct);
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
    }

    [Theory]
    [InlineData("kein JSON")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("""{"sources":"x"}""")]
    public async Task Damaged_file_is_kept_and_named(string content)
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllTextAsync(File_, content, Ct);
        var sources = Create();
        Assert.Empty(sources.Addresses);
        Assert.Contains("quellen.json ist nicht lesbar", sources.Error!.ToString());
        Assert.Equal(409, (await Refused(sources, _server.Repository("berta/wetter"))).Status);
        Assert.Equal(409, Assert.Throws<RejectedException>(() => sources.Remove("https://example.com/x", Anna)).Status);
        Assert.Equal(content, await File.ReadAllTextAsync(File_, Ct));
        // Der Katalog geht weiter.
        await sources.RefreshAsync(Ct);
        Assert.NotNull(sources.Toolbox!.State.Index);
    }

    [Fact]
    public async Task Single_bad_entry_is_only_left_out()
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllTextAsync(File_, """
            {"sources":[{"address":"https://example.com/a"},{"address":"http://example.com/b"},{"address":"https://EXAMPLE.com/c"},
            null,{},{"address":"https://example.com/a","home":true}],"neu":1}
            """, Ct);
        var sources = Create();
        Assert.Null(sources.Error);
        // Eine andere Schreibweise ist kein Fehler.
        Assert.Equal(["https://example.com/a", "https://example.com/c"], sources.Addresses);
        Assert.Equal(4, _logs.Messages.Count(message => message.Contains("quellen.json")));

        // Was von Hand hineinkam und nicht stimmt, überschreibt auch das nächste Speichern nicht.
        sources.Remove("https://example.com/a", Anna);
        var saved = await File.ReadAllTextAsync(File_, Ct);
        Assert.Contains("http://example.com/b", saved);
        Assert.DoesNotContain("https://example.com/a", saved);
        Assert.Equal(["https://example.com/c"], Create().Addresses);
    }

    [Fact]
    public async Task Address_is_not_added_when_it_cannot_be_saved()
    {
        var sources = Create();
        var address = _server.Repository("berta/wetter");
        await sources.AddAsync(address, Anna, Ct);
        var before = await File.ReadAllTextAsync(File_, Ct);
        // Scheitert auch als root.
        Directory.CreateDirectory(File_ + ".tmp");
        var refused = await Refused(sources, _server.Repository("berta/ping"));
        Assert.Equal(500, refused.Status);
        Assert.Contains("ließ sich auf dem Server nicht speichern", refused.Message);
        Assert.Equal(500, Assert.Throws<RejectedException>(() => sources.Remove(address, Anna)).Status);
        Assert.Equal([address], sources.Addresses);
        Assert.Equal(before, await File.ReadAllTextAsync(File_, Ct));
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
        Assert.Single(Create().Active.Last().State.Index!.Modules);
    }

    [Fact]
    public async Task Switched_off_sources_are_not_asked()
    {
        var address = _server.Repository("berta/wetter");
        await Create().AddAsync(address, Anna, Ct);
        var asked = _server.RequestsOf("berta/wetter");
        var off = Create(allow: false, catalog: false);
        Assert.Null(off.Toolbox);
        Assert.Empty(off.Active);
        await off.RefreshAsync(Ct);
        Assert.Equal([address], off.Addresses);
        Assert.Equal(asked, _server.RequestsOf("berta/wetter"));
        Assert.Equal(0, _server.ListRequests);
        off.Remove(address, Anna);
        Assert.Empty(Create().Addresses);
    }

    [Fact]
    public async Task Every_change_is_logged_with_user()
    {
        var sources = Create();
        var address = _server.Repository("berta/wetter");
        await sources.AddAsync(address, Anna, Ct);
        sources.Remove(address, Anna);
        Assert.Contains($"Source {address} added by anna ({Anna.Id})", _logs.Messages);
        Assert.Contains($"Source {address} removed by anna ({Anna.Id})", _logs.Messages);
    }

    [Fact]
    public async Task Requests_say_nothing_about_the_server()
    {
        var sources = Create();
        await sources.AddAsync(_server.Repository("berta/wetter"), Anna, Ct);
        await sources.RefreshAsync(Ct);
        Assert.All(_server.Requests, request =>
        {
            Assert.Empty(request.Headers.Keys.Except(["Host", "User-Agent", "If-None-Match"]));
            Assert.Equal("Toolbox", request.Headers.UserAgent);
        });
    }

    [Fact]
    public async Task Server_at_home_is_remembered_when_adding()
    {
        var own = _server.Repository("berta/wetter");
        var foreign = Foreign("berta/wetter");
        var sources = Create();
        Assert.True((await sources.AddAsync(own, Anna, Ct)).AtHome);
        Assert.False((await sources.AddAsync(foreign, Anna, Ct)).AtHome);
        Assert.Equal([(own, true), (foreign, false)], JsonDocument.Parse(await File.ReadAllTextAsync(File_, Ct)).RootElement
            .GetProperty("sources").EnumerateArray().Select(entry => (entry.GetProperty("address").GetString(), entry.GetProperty("home").GetBoolean())));

        // Später zeigt der fremde Name ins Heimnetz. Auch ein Neustart lässt ihn nicht hinein.
        _internet.Host("git.example.com", _server, IPAddress.Parse("192.168.178.1"));
        var again = Create();
        var before = _server.Requests.Count;
        await again.Active.Last().RefreshAsync(Ct);
        Assert.Contains("liegt im Heimnetz", again.Active.Last().State.Error!.ToString());
        Assert.Equal(before, _server.Requests.Count);
        await again.Active[1].RefreshAsync(Ct);
        Assert.Null(again.Active[1].State.Error);
    }

    [Fact]
    public async Task Foreign_address_that_redirects_home_is_not_added()
    {
        await using var home = await FakeCatalog.StartAsync();
        var sources = Create();
        var address = Foreign("berta/wetter");
        _server.RepositoryAnswers["berta/wetter"] = http =>
        {
            http.Response.StatusCode = 302;
            http.Response.Headers.Location = home.Address.ToString();
            return Task.CompletedTask;
        };
        var refused = await Refused(sources, address);
        Assert.Equal(400, refused.Status);
        Assert.Contains("liegt im Heimnetz", refused.Message);
        Assert.Equal(0, home.Connections);
        Assert.Empty(sources.Addresses);
    }

    private string Foreign(string repository)
        => new UriBuilder(_internet.Host("git.example.com", _server)) { Path = new Uri(_server.Repository(repository)).AbsolutePath }.Uri.ToString();

    private static Task<RejectedException> Refused(CatalogSources sources, string address)
        => Assert.ThrowsAsync<RejectedException>(() => sources.AddAsync(address, Anna, Ct));

    private CatalogSources Create(bool allow = true, bool catalog = true)
    {
        var http = FakeCatalog.CreateDownload(_clock, _internet);
        var sources = new CatalogSources(
            catalog ? _server.Address : null, allow,
            new ModuleStorage(Path.Combine(_temp, "module"), _temp, new Protection(false, false, false), false), http, _clock,
            LoggerFactory.Create(logging => logging.AddProvider(_logs)));
        _open.Add(sources);
        _open.Add(http);
        return sources;
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
            => Messages.Enqueue(format(state, exception));

        public void Dispose()
        {
        }
    }
}
