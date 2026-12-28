using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>
/// Schwere Aufgaben in Modulen im eigenen Prozess: der eine Platz, den der Kern vergibt, und der Rechenprozess im Modul. Über echtes
/// Kestrel wie <see cref="ModuleForwarderTests"/>, mit zwei Modulen, "eins" und "zwei".
/// </summary>
[Collection("Schwere Aufgaben")]
public sealed class ModuleHeavyTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly ConcurrentDictionary<string, ProbeCounts> _counts = new();
    private readonly ConcurrentQueue<string> _log = new();
    private readonly InProcessLauncher _launcher;
    private readonly ModuleProcesses _processes;
    private readonly WebApplication _core;
    // Nach echter Uhr: Ein Fehler soll den Lauf nicht anhalten.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(40);

    private readonly HttpClient _http = new() { Timeout = Patience };
    private Uri _address = null!;

    public ModuleHeavyTests()
    {
        foreach (var id in (string[])["eins", "zwei"])
            TestPackages.Install(Path.Combine(_folder, "m"), id, manifest: json =>
            {
                json.Remove("cleanupHours");
                json["heavy"]!.AsArray().Add("GET /redirect");
            });
        var modules = InstalledModules.Load(
            new ModuleStorage(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), Protection.None, false), NullLogger.Instance);
        _launcher = new InProcessLauncher(m => new ProbeModule(m.Id, CountsOf(m.Id)), _clock);
        _processes = new ModuleProcesses(
            ModuleCatalog.Load([], [], modules, NullLogger.Instance), _launcher,
            new ModuleBackups(Path.Combine(_folder, "b"), _clock), _clock, NullLogger<ModuleProcesses>.Instance);

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0").UseSockets(sockets => sockets.CreateBoundListenSocket = endpoint =>
        {
            var socket = SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
            // Linux vergrößert ihn sonst auf mehrere MB und schreibt erst weiter, wenn ein Drittel davon abgeholt ist.
            socket.SendBufferSize = 212_992;
            return socket;
        });
        builder.Services.AddRouting().AddProblemDetails();
        _core = builder.Build();
        var forwarder = new ModuleForwarder(
            _processes, new ModuleRoles(_core.Services.GetRequiredService<IServiceScopeFactory>(), new GroupSettings(false, null)),
            new HeavyTurn(_processes, new HostMemory(null), _clock), _core.Lifetime, _clock,
            LoggerFactory.Create(logging => logging.AddProvider(new LineLog(_log))).CreateLogger<ModuleForwarder>());
        _core.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ToolboxClaims.UserId, Guid.Empty.ToString("D")), new Claim(ToolboxClaims.Name, "anna"),
                    new Claim(ToolboxClaims.Kind, context.Request.Headers.ContainsKey("Test-Session") ? ToolboxClaims.Session : ToolboxClaims.Token),
                ],
                "test"));
            return next(context);
        });
        _core.UseRouting();
        foreach (var module in modules)
        {
            _core.Map($"/api/{module.Id}/{{**path}}", context => forwarder.ForwardAsync(context, module));
            // Wie eine Anfrage, die auf ein Update gewartet hat und noch die Version davor kennt.
            var before = module with { Manifest = module.Manifest! with { Heavy = [] } };
            _core.Map($"/veraltet/api/{module.Id}/{{**path}}", (RequestDelegate)(context =>
            {
                context.Request.Path = context.Request.Path.Value!["/veraltet".Length..];
                var request = context.Features.GetRequiredFeature<IHttpRequestFeature>();
                request.RawTarget = request.RawTarget["/veraltet".Length..];
                return forwarder.ForwardAsync(context, before);
            }));
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ProbeCounts CountsOf(string id) => _counts.GetOrAdd(id, _ => new ProbeCounts());

    public async ValueTask InitializeAsync()
    {
        await _core.StartAsync(Ct);
        _address = new Uri(_core.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        _http.BaseAddress = _address;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _core.StopAsync(new CancellationToken(canceled: true));
        await _core.DisposeAsync();
        await _processes.StopAsync(CancellationToken.None);
        Directory.Delete(_folder, recursive: true);
    }

    // ---- Der Platz im Kern

    [Fact]
    public async Task Two_modules_never_compute_at_once()
    {
        var first = await OccupyAsync("eins");
        var second = _http.GetAsync("/api/zwei/heavy/wait?go=" + Go("zwei"), Ct);
        await StaysOutAsync("zwei");
        // Es wurde dafür auch nicht geweckt.
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("zwei"));

        await FinishAsync("eins");
        (await first).EnsureSuccessStatusCode();
        await Until(() => CountsOf("zwei").Waiting == 1);
        await FinishAsync("zwei");
        (await second).EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("GET", "/api/eins/heavy/WAIT")]
    [InlineData("GET", "/api/eins/heavy/wait/")]
    [InlineData("GET", "/api/eins/heavy/w%61it")]
    [InlineData("GET", "/api/eins/%68eavy/wait")]
    [InlineData("GET", "/api/eins/x/../heavy/wait")]
    [InlineData("GET", "/api/eins/x/%2e%2e/heavy/wait")]
    [InlineData("GET", "/API/EINS/HEAVY/WAIT")]
    [InlineData("get", "/api/eins/heavy/wait")]
    [InlineData("GET", "/veraltet/api/eins/heavy/wait")]
    public async Task Other_spellings_wait_too(string method, string path)
    {
        var first = await OccupyAsync("zwei");
        var second = RawAsync($"{method} {path}?go={Go("eins")} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n");
        await StaysOutAsync("eins");

        await FinishAsync("zwei");
        (await first).EnsureSuccessStatusCode();
        await FinishAsync("eins");
        Assert.StartsWith("HTTP/1.1 200", await second);
    }

    /// <summary>Was die Sperre nicht erkennt, erreicht auch die Route nicht.</summary>
    [Theory]
    [InlineData("/api/eins/heavy/wait%2F")]
    [InlineData("/api/eins/heavy%2Fwait")]
    [InlineData("/api/eins/heavy/w%2561it")]
    [InlineData("/api/eins/heavy/wait%00")]
    public async Task Spellings_without_a_turn_have_no_route(string path)
        => Assert.Matches(
            "^HTTP/1.1 40[04]", await RawAsync($"GET {path} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"));

    [Fact]
    public async Task After_30_seconds_the_answer_is_503()
    {
        var first = await OccupyAsync("eins");
        var second = _http.GetAsync("/api/zwei/heavy/wait", Ct);
        await StaysOutAsync("zwei");

        _clock.Advance(TimeSpan.FromSeconds(29));
        await StaysOutAsync("zwei");
        Assert.False(second.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));
        using var busy = await second;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.NotNull(busy.Headers.RetryAfter);
        Assert.Equal("Die Toolbox ist gerade beschäftigt. Versuch es gleich noch einmal.", await Detail(busy));
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("zwei"));
        await FinishAsync("eins");
        (await first).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Waiting_and_starting_count_towards_the_90_seconds()
    {
        var first = await OccupyAsync("eins");
        var second = _http.GetAsync("/api/zwei/heavy/wait?go=" + Go("zwei"), Ct);
        await StaysOutAsync("zwei");
        _clock.Advance(TimeSpan.FromSeconds(20));
        await FinishAsync("eins");
        Assert.Equal("90", await (await first).Content.ReadAsStringAsync(Ct));

        await Until(() => CountsOf("zwei").Waiting == 1);
        await FinishAsync("zwei");
        Assert.Equal("70", await (await second).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task No_answer_after_90_seconds_is_504()
    {
        var call = await OccupyAsync("eins");
        _clock.Advance(TimeSpan.FromSeconds(89));
        await Task.Delay(200, Ct);
        Assert.False(call.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.GatewayTimeout, (await call).StatusCode);
        await FreeAfterTwoSecondsAsync("zwei");
    }

    /// <summary>Bei anderen Routen zählt das Hochladen nicht mit. Hier hielte ein langsames alle Module auf.</summary>
    [Fact]
    public async Task A_slow_upload_gives_the_turn_back_after_90_seconds()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_address.Host, _address.Port, Ct);
        var stream = client.GetStream();
        await stream.WriteAsync("POST /api/eins/heavy/wait HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1000\r\n\r\nabc"u8.ToArray(), Ct);
        await Until(() => CountsOf("eins").Waiting == 1);

        _clock.Advance(TimeSpan.FromSeconds(90));
        var line = new byte[12];
        await stream.ReadExactlyAsync(line, Ct).AsTask().WaitAsync(Patience, Ct);

        Assert.Equal("HTTP/1.1 408", Encoding.ASCII.GetString(line));
        await FreeAfterTwoSecondsAsync("zwei");
    }

    [Fact]
    public async Task After_an_abort_the_turn_is_free_two_seconds_later()
    {
        using var leave = new CancellationTokenSource();
        var call = _http.GetAsync("/api/eins/heavy/wait", leave.Token);
        await Until(() => CountsOf("eins").Waiting == 1);
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Until(() => CountsOf("eins").Cancelled == 1);

        await FreeAfterTwoSecondsAsync("zwei");
    }

    [Fact]
    public async Task Someone_who_leaves_the_queue_does_not_block_the_next()
    {
        var first = await OccupyAsync("eins");
        using var leave = new CancellationTokenSource();
        var waiting = _http.GetAsync("/api/zwei/heavy/wait", leave.Token);
        await StaysOutAsync("zwei");
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        await FinishAsync("eins");
        (await first).EnsureSuccessStatusCode();
        using var next = await _http.PostAsync("/api/zwei/heavy/echo", new StringContent("x"), Ct);
        Assert.Equal("x", await next.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_crash_or_a_failed_start_gives_the_turn_back()
    {
        var fails = true;
        _launcher.Replace = (_, _) => fails ? throw new IOException("Testfehler") : null;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.GetAsync("/api/eins/heavy/wait", Ct)).StatusCode);
        fails = false;

        // Das Ende des Moduls mitten in der Aufgabe. Danach ist auch sein Rechenprozess weg, darauf wartet der Kern schon.
        var call = await OccupyAsync("zwei");
        _processes.SetEnabled("zwei", false);
        Assert.Equal(HttpStatusCode.NotFound, (await call).StatusCode);
        await FreeAfterTwoSecondsAsync("eins");
    }

    /// <summary>Den Inhalt der Umleitung liest der Kern nicht, das Modul rechnet also vielleicht noch.</summary>
    [Theory]
    [InlineData("Test-Session")]
    [InlineData(ModuleForwarder.PageHeader)]
    public async Task A_refused_redirect_gives_the_turn_back_two_seconds_later(string header)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/eins/redirect?status=302&to=https%3A%2F%2Fexample.com%2F");
        request.Headers.Add(header, Guid.Empty.ToString("D"));
        using var refused = await _http.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Null(refused.Headers.Location);

        await FreeAfterTwoSecondsAsync("zwei");
    }

    [Fact]
    public async Task Other_routes_do_not_wait()
    {
        var first = await OccupyAsync("eins");
        Assert.Equal("pong", await _http.GetStringAsync("/api/zwei/ping", Ct));
        Assert.Equal("pong", await _http.GetStringAsync("/api/eins/ping", Ct));
        // Derselbe Weg mit einer Methode, die nicht genannt ist.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.DeleteAsync("/api/eins/heavy/wait", Ct)).StatusCode);
        await FinishAsync("eins");
        (await first).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_header_cannot_come_from_outside()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/eins/whoami");
        request.Headers.Add("Toolbox-Heavy", "5000");
        using var response = await _http.SendAsync(request, Ct);
        var view = (await response.Content.ReadFromJsonAsync<WhoAmI>(Ct))!;
        Assert.DoesNotContain("Toolbox-Heavy", view.Headers.Keys, StringComparer.OrdinalIgnoreCase);

        await FinishAsync("eins");
        using var heavy = new HttpRequestMessage(HttpMethod.Get, "/api/eins/heavy/wait?go=" + Go("eins"));
        heavy.Headers.Add("Toolbox-Heavy", "5000");
        using var answer = await _http.SendAsync(heavy, Ct);
        Assert.Equal("90", await answer.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Hängt das Programm mitten im Ergebnis, bekommt der Nächste trotzdem den Platz.</summary>
    [Fact]
    public async Task Each_further_piece_has_90_seconds()
    {
        var path = Path.Combine(_folder, "hängt");
        using var request = new HttpRequestMessage(HttpMethod.Post, Echo("eins", "stuck", path));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        var body = await response.Content.ReadAsStreamAsync(Ct);
        await body.ReadExactlyAsync(new byte[10], Ct);
        var rest = body.ReadAsync(new byte[1], Ct).AsTask();
        var process = await ProcessAsync(path);
        await Task.Delay(200, Ct);

        _clock.Advance(TimeSpan.FromSeconds(80));
        await Task.Delay(200, Ct);
        Assert.False(rest.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<IOException>(() => rest.WaitAsync(Patience, Ct));
        await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
        await FreeAfterTwoSecondsAsync("zwei");
    }

    // ---- Das Ergebnis abholen

    /// <summary>Ein Handy verlässt mitten im Download das WLAN. Seine Verbindung bleibt offen, ohne dass noch jemand liest.</summary>
    [Fact]
    public async Task Whoever_stops_reading_loses_the_turn_after_30_seconds()
    {
        var path = Path.Combine(_folder, "steht");
        using var recipient = Recipient();
        await using var result = await LargeResultAsync(recipient, path);
        using var process = await ProcessAsync(path);
        await result.ReadExactlyAsync(new byte[10_000_000], Ct);
        // Bis auch der letzte Puffer voll ist und der Kern wirklich wartet.
        await Task.Delay(1000, Ct);

        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(300, Ct);
        Assert.False(process.HasExited);
        _clock.Advance(TimeSpan.FromSeconds(1));

        await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
        await FreeAfterTwoSecondsAsync("zwei");
        // Was noch unterwegs war, kommt an. Als fertig gilt es nicht.
        await Assert.ThrowsAnyAsync<IOException>(() => result.CopyToAsync(Stream.Null, Ct).WaitAsync(Patience, Ct));
    }

    /// <summary>
    /// Der Kern gibt den Platz 2 Sekunden nach dem Abbruch weiter. Erführe das Modul erst dann davon, rechneten zwei zugleich.
    /// </summary>
    [Fact]
    public async Task The_module_learns_at_once_that_nobody_reads()
    {
        // Nach echter Uhr, und der Rechner kann ausgelastet sein: Einmal schnell genügt. Wartete der Kern, wären es immer etwa 2 Sekunden.
        var fastest = TimeSpan.MaxValue;
        for (var i = 0; i < 3 && fastest > TimeSpan.FromSeconds(1.5); i++)
        {
            var path = Path.Combine(_folder, "rinnt" + i);
            using var recipient = Recipient();
            await using var result = await ResultAsync(recipient, "trickle", path);
            using var process = await ProcessAsync(path);
            // In Schritten, denn auch im Modul läuft eine Frist, sobald die Puffer bis dorthin voll sind. Sie soll später ablaufen.
            _log.Clear();
            for (var wait = 1; wait < 4000 && !_log.Any(line => line.Contains("was not accepted in time")); wait++)
            {
                await Task.Delay(20, Ct);
                if (wait % 20 == 0)
                    _clock.Advance(TimeSpan.FromSeconds(3));
            }
            Assert.Contains(_log, line => line.Contains("was not accepted in time"));
            var clock = Stopwatch.StartNew();
            await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
            fastest = clock.Elapsed < fastest ? clock.Elapsed : fastest;
            await Task.Delay(500, Ct);
            _clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.InRange(fastest, TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
    }

    /// <summary>25 MB über 2 Mbit/s dauern 100 Sekunden.</summary>
    [Fact]
    public async Task A_slow_connection_still_gets_everything()
    {
        using var recipient = Recipient();
        await using var result = await LargeResultAsync(recipient, Path.Combine(_folder, "langsam"));
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(300, Ct);
            _clock.Advance(TimeSpan.FromSeconds(20));
            await result.ReadExactlyAsync(new byte[5_000_000], Ct).AsTask().WaitAsync(Patience, Ct);
        }
        Assert.Equal(0, await result.ReadAsync(new byte[1], Ct));
    }

    /// <summary>Jedes Stück kommt rechtzeitig an, aber alles zusammen dauert zu lange.</summary>
    [Fact]
    public async Task Sending_takes_three_minutes_at_most()
    {
        var path = Path.Combine(_folder, "tropft");
        using var recipient = Recipient();
        await using var result = await LargeResultAsync(recipient, path);
        using var process = await ProcessAsync(path);
        var seconds = 0;
        while (seconds < 400)
        {
            await Task.Delay(500, Ct);
            if (process.HasExited)
                break;
            _clock.Advance(TimeSpan.FromSeconds(20));
            seconds += 20;
            try
            {
                await result.ReadExactlyAsync(new byte[500_000], Ct);
            }
            catch (IOException)
            {
                break;
            }
        }
        // Etwas mehr, falls der Rechner gerade so langsam ist, dass ein Schritt der Uhr nicht aufs Verschicken fällt.
        Assert.InRange(seconds, 180, 240);
        await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
        await FreeAfterTwoSecondsAsync("zwei");
    }

    // ---- Knapper Speicher

    /// <summary>
    /// Während das eine Modul rechnet, ruft jemand laufend das andere auf, das der Kern vor jeder Aufgabe schlafen legt. Keine
    /// dieser Anfragen darf scheitern.
    /// </summary>
    [Fact]
    public async Task A_request_during_falling_asleep_gets_through()
    {
        using var end = new CancellationTokenSource();
        var calls = Enumerable.Range(0, 4).Select(async _ =>
        {
            while (!end.IsCancellationRequested)
            {
                using var response = await _http.GetAsync("/api/zwei/ping", Ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                await Task.Delay(Random.Shared.Next(20), Ct);
            }
        }).ToArray();
        await FinishAsync("eins");
        for (var i = 0; i < 40; i++)
        {
            await Until(() => _processes.StateOf("zwei") == ModuleState.Running);
            using var heavy = await _http.GetAsync("/api/eins/heavy/wait?go=" + Go("eins"), Ct);
            Assert.Equal(HttpStatusCode.OK, heavy.StatusCode);
        }
        await end.CancelAsync();
        await Task.WhenAll(calls);
        // Sonst hätte der Test nichts geprüft.
        Assert.InRange(_launcher.Starts, 5, int.MaxValue);
    }

    // ---- Der Rechenprozess im Modul

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(20_000_000)]
    public async Task The_result_arrives(int size)
    {
        var data = new byte[size];
        Random.Shared.NextBytes(data);
        using var response = await _http.PostAsync(Echo("eins", "echo"), new ByteArrayContent(data), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-test", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(data, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task A_missing_entry_is_named()
    {
        var log = new ConcurrentQueue<string>();
        _launcher.ReplaceServices = services => services.AddSingleton<ILoggerProvider>(new LineLog(log));

        using var response = await _http.PostAsync("/api/eins/heavy/Missing/", new ByteArrayContent([]), Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("module.json", await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains(log, line => line.Contains("The route \"POST /heavy/missing\" is missing under \"heavy\" in module.json."));
    }

    /// <summary>Sonst bekäme der Nutzer den Text des Kerns, der nichts über die Aufgabe weiß.</summary>
    [Fact]
    public async Task The_module_ends_before_the_core()
    {
        var path = Path.Combine(_folder, "langsam");
        var call = _http.PostAsync(Echo("eins", "hold", path), new ByteArrayContent([]), Ct);
        using var process = await ProcessAsync(path);
        _clock.Advance(TimeSpan.FromSeconds(87));
        await Task.Delay(200, Ct);
        Assert.False(call.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));
        using var response = await call;

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Testdauer", await Detail(response));
        Assert.True(process.HasExited);
        // Es kam eine ganze Antwort, also ist der Platz sofort frei.
        using var next = await _http.PostAsync(Echo("zwei", "echo"), new StringContent("x"), Ct);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("module ends")]
    public async Task No_computing_process_is_left(string way)
    {
        var path = Path.Combine(_folder, "rechnet");
        using var leave = new CancellationTokenSource();
        var call = _http.PostAsync(Echo("eins", "hold", path), new ByteArrayContent([]), leave.Token);
        using var process = await ProcessAsync(path);

        if (way == "abort")
            await leave.CancelAsync();
        else
            await _processes.StopAsync("eins", Ct);

        await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
        await Assert.ThrowsAnyAsync<Exception>(async () => (await call).EnsureSuccessStatusCode());
        // Das Modul läuft im Testprozess, der Ordner liegt also nicht in seinem Zwischenordner.
        var temp = await File.ReadAllTextAsync(path + ".temp", Ct);
        Assert.Contains("toolbox-aufgabe-", temp);
        await Until(() => !Directory.Exists(temp));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public async Task Rejections_of_the_program_keep_status_and_language(string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Echo("eins", "reject")) { Content = new StringContent("x") };
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var response = await _http.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal($"Testablehnung {language}", await Detail(response));
    }

    // ---- Hilfen

    private static string Echo(string id, string mode, string path = "")
        => $"/api/{id}/heavy/echo?mode={mode}&path={Uri.EscapeDataString(path)}";

    /// <summary>Nimmt wenig auf Vorrat an. Sonst verschwände das halbe Ergebnis in den Puffern des Systems.</summary>
    private HttpClient Recipient() => new(new SocketsHttpHandler
    {
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { ReceiveBufferSize = 65_536 };
            await socket.ConnectAsync(context.DnsEndPoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        },
    }) { BaseAddress = _address, Timeout = Patience };

    private static Task<Stream> LargeResultAsync(HttpClient recipient, string path) => ResultAsync(recipient, "large", path);

    private static async Task<Stream> ResultAsync(HttpClient recipient, string mode, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Echo("eins", mode, path));
        var response = await recipient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStreamAsync(Ct);
    }

    private string Go(string id) => Path.Combine(_folder, id + ".go");

    private Task FinishAsync(string id) => File.WriteAllTextAsync(Go(id), "", Ct);

    /// <summary>Belegt den Platz, bis <see cref="FinishAsync"/> ihn freigibt.</summary>
    private async Task<Task<HttpResponseMessage>> OccupyAsync(string id)
    {
        var call = _http.GetAsync($"/api/{id}/heavy/wait?go={Go(id)}", Ct);
        await Until(() => CountsOf(id).Waiting == 1);
        return call;
    }

    /// <summary>Gibt einer Anfrage Zeit, das Modul fälschlich zu erreichen.</summary>
    private async Task StaysOutAsync(string id)
    {
        await Task.Delay(300, Ct);
        Assert.Equal(0, CountsOf(id).Waiting);
    }

    /// <summary>Das Modul meldet nicht, wann sein Rechenprozess weg ist, deshalb wartet der Kern noch kurz.</summary>
    private async Task FreeAfterTwoSecondsAsync(string id)
    {
        await FinishAsync(id);
        // Erst muss der Kern gemerkt haben, dass die Anfrage zu Ende ist.
        await Task.Delay(500, Ct);
        var next = _http.PostAsync(Echo(id, "echo"), new StringContent("x"), Ct);
        await Task.Delay(500, Ct);
        _clock.Advance(TimeSpan.FromSeconds(1.9));
        await Task.Delay(1500, Ct);
        Assert.False(next.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(HttpStatusCode.OK, (await next).StatusCode);
    }

    private static async Task<Process> ProcessAsync(string path)
    {
        await Until(() => File.Exists(path));
        return Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(path, Ct), CultureInfo.InvariantCulture));
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    private async Task<string> RawAsync(string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_address.Host, _address.Port, Ct);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request), Ct);
        using var reader = new StreamReader(client.GetStream());
        return await reader.ReadToEndAsync(Ct).WaitAsync(Patience, Ct);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 2000 && !condition(); i++)
            await Task.Delay(10, Ct);
        Assert.True(condition());
    }

    private sealed class LineLog(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}

/// <summary>Module im Kern und in eigenen Prozessen teilen sich den Platz, im ganzen Kern.</summary>
[Collection("Schwere Aufgaben")]
public sealed class SharedTurnTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good"]) { Packages = ["probe"] };
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task The_turn_also_counts_for_modules_in_the_core()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = await _factory.CreateTokenClient("anna", "good", "probe");
        var path = Path.Combine(_temp, "rechnet");
        var first = client.PostAsync($"/api/good/heavy?mode=hold&path={path}", new ByteArrayContent([]), ct);
        while (!File.Exists(path) && !first.IsCompleted)
            await Task.Delay(20, ct);

        var second = client.PostAsync("/api/probe/heavy/echo", new StringContent("x"), ct);
        await Task.Delay(1000, ct);
        Assert.False(second.IsCompleted);
        await File.WriteAllTextAsync(path + ".go", "", ct);

        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        Assert.Equal("x", await (await second).Content.ReadAsStringAsync(ct));
    }

    /// <summary>Rechnet ein Modul im Kern, gilt dieselbe Frist. Der Platz wird erst frei, wenn sein Rechenprozess weg ist.</summary>
    [Fact]
    public async Task Whoever_stops_reading_from_a_module_in_the_core_loses_the_turn_too()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = await _factory.CreateTokenClient("anna", "good", "probe");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/good/heavy?mode=echo&path=")
        {
            Content = new ByteArrayContent(new byte[5_000_000]),
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await using var result = await response.Content.ReadAsStreamAsync(ct);
        await result.ReadExactlyAsync(new byte[1_000_000], ct);
        await Task.Delay(1000, ct);

        _factory.Clock.Advance(TimeSpan.FromSeconds(29));
        var next = client.PostAsync("/api/probe/heavy/echo", new StringContent("x"), ct);
        await Task.Delay(1000, ct);
        Assert.False(next.IsCompleted);
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));

        using var answer = await next.WaitAsync(TimeSpan.FromSeconds(40), ct);
        Assert.Equal("x", await answer.Content.ReadAsStringAsync(ct));
        await Assert.ThrowsAnyAsync<IOException>(() => result.CopyToAsync(Stream.Null, ct));
    }
}
