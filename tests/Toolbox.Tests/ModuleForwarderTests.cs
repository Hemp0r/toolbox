using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>
/// Das Durchreichen über echtes Kestrel auf beiden Seiten: Der Testserver kennt weder die Adresse, wie sie auf der Leitung
/// steht, noch abgebrochene Verbindungen. Zugriff und Kopfzeilen des ganzen Kerns prüft <see cref="PackageModuleTests"/>.
/// </summary>
public sealed class ModuleForwarderTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly ProbeCounts _counts = new();
    private readonly ModuleProcesses _processes;
    private readonly WebApplication _core;
    private HttpClient _http = null!;
    private Uri _address = null!;

    public ModuleForwarderTests()
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe");
        var module = InstalledModules.Load(
            new ModuleStorage(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), Protection.None, false), NullLogger.Instance).Single();
        _processes = new ModuleProcesses(
            ModuleCatalog.Load([], [], [module], NullLogger.Instance),
            new InProcessLauncher(m => new ProbeModule(m.Id, _counts), _clock),
            new ModuleBackups(Path.Combine(_folder, "b"), _clock), _clock, NullLogger<ModuleProcesses>.Instance);

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        builder.Services.AddRouting().AddProblemDetails();
        _core = builder.Build();
        var forwarder = new ModuleForwarder(
            _processes, new ModuleRoles(_core.Services.GetRequiredService<IServiceScopeFactory>(), new GroupSettings(false, null)), new HeavyTurn(_processes, new HostMemory(null), _clock), _core.Lifetime, _clock, NullLogger<ModuleForwarder>.Instance);
        _core.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ToolboxClaims.UserId, Guid.Empty.ToString("D")), new Claim(ToolboxClaims.Name, "anna"),
                    new Claim(ToolboxClaims.Kind, ToolboxClaims.Token),
                ],
                "test"));
            return next(context);
        });
        _core.UseRouting();
        _core.Map("/api/probe/{**path}", context => forwarder.ForwardAsync(context, module));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _core.StartAsync(Ct);
        _address = new Uri(_core.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        _http = new HttpClient { BaseAddress = _address, Timeout = Timeout.InfiniteTimeSpan };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _core.StopAsync(new CancellationToken(canceled: true));
        await _core.DisposeAsync();
        await _processes.StopAsync(CancellationToken.None);
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("/api/probe/%252e%252e/%252e%252e/_toolbox/cleanup")]
    [InlineData("/api/probe/%252e%252e%252f%252e%252e%252f_toolbox/cleanup")]
    [InlineData("/api/probe/%2e%2e/%2e%2e/_toolbox/cleanup")]
    [InlineData("/api/probe/..%2f..%2f_toolbox/cleanup")]
    [InlineData("/api/probe/../../_toolbox/cleanup")]
    [InlineData("/api/probe/..\\..\\_toolbox/cleanup")]
    [InlineData("/api/probe//../../../_toolbox/cleanup")]
    [InlineData("http://localhost/api/probe/../../_toolbox/cleanup")]
    [InlineData("http://localhost/api/probe/ping")]
    public async Task Path_cannot_escape(string target)
    {
        var answer = await RawAsync($"POST {target} HTTP/1.1\r\nHost: localhost\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        Assert.Matches("^HTTP/1.1 4", answer);
        Assert.Equal("[]", await _http.GetStringAsync("/api/probe/notes", Ct));
    }

    [Theory]
    [InlineData("/api/probe/echo/b%2Fc%20d?x=%2F&y=ä", "/api/probe/echo/b%2Fc%20d?x=%2F&y=%C3%A4")]
    [InlineData("/api/probe/echo/%252e%252e/x", "/api/probe/echo/%2e%2e/x")]
    [InlineData("/api/probe/echo/", "/api/probe/echo/")]
    public async Task Address_arrives_unchanged(string address, string expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(
            _address.GetLeftPart(UriPartial.Authority) + address.Replace("ä", "%C3%A4"),
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }));
        using var response = await _http.SendAsync(request, Ct);
        Assert.Equal(expected, Uri.UnescapeDataString(response.Content.Headers.GetValues("Content-Location").Single()));
    }

    [Theory]
    [InlineData("GET", null)]
    [InlineData("POST", "daten")]
    [InlineData("POST", "")]
    [InlineData("PUT", "daten")]
    [InlineData("PATCH", "daten")]
    [InlineData("DELETE", null)]
    [InlineData("OPTIONS", null)]
    [InlineData("QUERY", "daten")]
    public async Task Method_and_body_arrive(string method, string? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/probe/echo/x");
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "text/x-test");
        using var response = await _http.SendAsync(request, Ct);
        Assert.Equal(method, response.Content.Headers.GetValues("Content-Language").Single());
        Assert.Equal(body ?? "", await response.Content.ReadAsStringAsync(Ct));
        if (body is not null)
            Assert.Equal("text/x-test; charset=utf-8", response.Content.Headers.ContentType!.ToString());
    }

    [Fact]
    public async Task Head_has_no_body()
    {
        using var response = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/probe/echo/x"), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Announced_large_body_is_413_without_waking_the_module()
    {
        var answer = await RawAsync(
            "POST /api/probe/echo/x HTTP/1.1\r\nHost: localhost\r\nContent-Length: 30000001\r\nConnection: close\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 413", answer);
        Assert.Equal(ModuleState.Asleep, _processes.StateOf("probe"));
    }

    [Fact]
    public async Task Unannounced_large_body_is_413()
    {
        // Von Hand, denn der Client verlöre die Antwort, wenn der Kern beim Hochladen auflegt.
        using var client = new TcpClient();
        await client.ConnectAsync(_address.Host, _address.Port, Ct);
        var stream = client.GetStream();
        await stream.WriteAsync(
            "POST /api/probe/echo/x HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n"u8.ToArray(), Ct);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{30_000_001:x}\r\n"), Ct);
        await stream.WriteAsync(new byte[30_000_001], Ct);
        var line = new byte[12];
        await stream.ReadExactlyAsync(line, Ct);
        Assert.Equal("HTTP/1.1 413", Encoding.ASCII.GetString(line));
    }

    [Fact]
    public async Task Largest_body_arrives()
    {
        using var response = await _http.PostAsync("/api/probe/echo/x", new ByteArrayContent(new byte[30_000_000]), Ct);
        Assert.Equal(30_000_000, (await response.Content.ReadAsByteArrayAsync(Ct)).Length);
    }

    [Fact]
    public async Task Slow_answer_is_504_after_90_seconds()
    {
        var call = _http.GetAsync("/api/probe/slow", Ct);
        await Until(() => _counts.Waiting > 0);
        _clock.Advance(TimeSpan.FromSeconds(89));
        await Task.Delay(100, Ct);
        Assert.False(call.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));
        using var response = await call;
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Contains("nicht rechtzeitig", await response.Content.ReadAsStringAsync(Ct));
        await Until(() => _counts.Waiting == 0);
    }

    [Fact]
    public async Task Slow_upload_does_not_count()
    {
        var gate = new TaskCompletionSource();
        var content = new ChunkedContent(10) { Gate = gate.Task };
        var call = _http.PostAsync("/api/probe/echo/x", content, Ct);
        await content.Reached.WaitAsync(Ct);
        await Until(() => _processes.StateOf("probe") == ModuleState.Running);
        await Task.Delay(100, Ct);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(100, Ct);
        gate.SetResult();
        using var response = await call;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10, (await response.Content.ReadAsByteArrayAsync(Ct)).Length);
    }

    [Fact]
    public async Task Stream_arrives_in_pieces()
    {
        var go = Path.Combine(_folder, "go");
        using var response = await _http.GetAsync(
            $"/api/probe/stream?go={go}", HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("stück 1", await reader.ReadLineAsync(Ct));
        await File.WriteAllTextAsync(go, "", Ct);
        Assert.Equal("stück 2", await reader.ReadLineAsync(Ct));
        Assert.Null(await reader.ReadLineAsync(Ct));
    }

    [Fact]
    public async Task Stream_ends_after_ten_minutes()
    {
        using var response = await _http.GetAsync("/api/probe/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("stück 1", await reader.ReadLineAsync(Ct));
        await Until(() => _counts.Waiting > 0);

        _clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        await Task.Delay(100, Ct);
        Assert.True(_counts.Waiting > 0);
        Assert.Equal(ModuleState.Running, _processes.StateOf("probe"));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<IOException>(() => reader.ReadLineAsync(Ct).AsTask());
        await Until(() => _counts.Waiting == 0);
    }

    [Fact]
    public async Task Open_stream_ends_when_the_toolbox_stops()
    {
        using var response = await _http.GetAsync("/api/probe/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        await Until(() => _counts.Waiting > 0);
        var stop = _core.StopAsync(Ct);
        await Until(() => _core.Lifetime.ApplicationStopping.IsCancellationRequested);
        await Task.Delay(100, Ct);
        Assert.False(stop.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await stop.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Request_during_an_update_is_told_so()
    {
        var call = _http.GetAsync("/api/probe/slow", Ct);
        await Until(() => _counts.Waiting > 0);
        var holding = _processes.HoldAsync("probe", Ct);
        await Task.Delay(100, Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var response = await call;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter!.Delta);
        Assert.Contains("„Probe“ wird gerade aktualisiert", await response.Content.ReadAsStringAsync(Ct));
        await (await holding).DisposeAsync();
        Assert.Equal("pong", await _http.GetStringAsync("/api/probe/ping", Ct));
    }

    [Fact]
    public async Task Download_with_a_length_may_take_longer()
    {
        var go = Path.Combine(_folder, "go");
        using var response = await _http.GetAsync(
            $"/api/probe/download?go={go}", HttpCompletionOption.ResponseHeadersRead, Ct);
        _clock.Advance(TimeSpan.FromMinutes(30));
        await Task.Delay(100, Ct);
        await File.WriteAllTextAsync(go, "", Ct);
        Assert.Equal("1234567890", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Half_an_answer_never_counts_as_finished()
        => await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetByteArrayAsync("/api/probe/half", Ct));

    [Fact]
    public async Task Client_leaving_cancels_the_request_in_the_module()
    {
        using var leave = new CancellationTokenSource();
        var call = _http.GetAsync("/api/probe/slow", leave.Token);
        await Until(() => _counts.Waiting > 0);
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Until(() => _counts.Cancelled > 0);
    }

    [Fact]
    public async Task Answer_without_reading_the_body_arrives()
    {
        using var response = await _http.PostAsync("/api/probe/ignore", new ByteArrayContent(new byte[5_000_000]), Ct);
        Assert.Equal((HttpStatusCode)418, response.StatusCode);
    }

    /// <summary>
    /// Das Modul lehnt sofort ab, der Nutzer lädt noch hoch. Kestrel im Modul wartet darauf nur 5 Sekunden und schließt dann die
    /// Verbindung. Der Nutzer sah statt der Meldung, das Modul sei abgestürzt.
    /// </summary>
    [Fact]
    public async Task Early_answer_arrives_after_a_slow_upload()
    {
        using var response = await _http.PostAsync("/api/probe/ignore", new SlowContent(TimeSpan.FromSeconds(7)), Ct);
        Assert.Equal((HttpStatusCode)418, response.StatusCode);
    }

    /// <summary>Kommt nach und nach, aber nie so langsam, dass der Kern aufgibt.</summary>
    private sealed class SlowContent(TimeSpan duration) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            while (System.Diagnostics.Stopwatch.GetElapsedTime(start) < duration)
            {
                await stream.WriteAsync(new byte[10_000], Ct);
                await stream.FlushAsync(Ct);
                await Task.Delay(50, Ct);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Header_with_umlauts_arrives()
    {
        // Cloudflare schickt so den Ort des Nutzers.
        var request = Encoding.UTF8.GetBytes(
            "GET /api/probe/whoami HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nCF-IPCity: Zürich\r\n\r\n");
        var answer = await RawAsync(request);
        Assert.StartsWith("HTTP/1.1 200", answer);
        Assert.Contains("rich", answer);
        Assert.DoesNotContain("Z?rich", answer);
    }

    /// <summary>
    /// Beim Hochladen folgt der Browser immer, bei 307 sogar mit Methode, Body und Cookie. Ein Modul löste damit auf seiner
    /// Seite Anfragen an den Kern aus.
    /// </summary>
    [Theory]
    [InlineData(301)]
    [InlineData(307)]
    public async Task Module_page_never_gets_a_redirect(int status)
    {
        var path = $"/api/probe/redirect?to=%2Fapi%2Ftokens&status={status}";
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = _address };
        Assert.Equal(status, (int)(await http.GetAsync(path, Ct)).StatusCode);

        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add(ModuleForwarder.PageHeader, "1");
        var response = await http.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Upgrade_is_not_forwarded()
    {
        var answer = await RawAsync(
            "GET /api/probe/whoami HTTP/1.1\r\nHost: localhost\r\nConnection: close, Upgrade, X-Nur-Hier\r\n"
            + "Upgrade: websocket\r\nX-Nur-Hier: 1\r\nX-Bleibt: 1\r\nTE: trailers\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200", answer);
        Assert.DoesNotContain("websocket", answer);
        Assert.DoesNotContain("X-Nur-Hier", answer);
        Assert.DoesNotContain("trailers", answer);
        Assert.Contains("X-Bleibt", answer);
    }

    private Task<string> RawAsync(string request) => RawAsync(Encoding.ASCII.GetBytes(request));

    private async Task<string> RawAsync(byte[] request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(_address.Host, _address.Port, Ct);
        var stream = client.GetStream();
        await stream.WriteAsync(request, Ct);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Ct);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10, Ct);
        Assert.True(condition());
    }

    /// <summary>Ein Body ohne Längenangabe.</summary>
    private sealed class ChunkedContent(int length) : HttpContent
    {
        private readonly TaskCompletionSource _reached = new();

        /// <summary>Hält nach dem ersten Byte an, bis das hier erledigt ist.</summary>
        public Task Gate { get; init; } = Task.CompletedTask;

        public Task Reached => _reached.Task;

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(new byte[1]);
            await stream.FlushAsync();
            _reached.TrySetResult();
            await Gate;
            var chunk = new byte[65536];
            for (var left = length - 1; left > 0; left -= chunk.Length)
                await stream.WriteAsync(chunk.AsMemory(0, Math.Min(left, chunk.Length)));
        }

        protected override bool TryComputeLength(out long size)
        {
            size = 0;
            return false;
        }
    }
}
