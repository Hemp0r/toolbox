using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Toolbox.Tests;

/// <summary>Schwere Aufgaben im echten Kern, mit dem Programm des Testmoduls in zwei Modulen.</summary>
[Collection("Schwere Aufgaben")]
public sealed class HeavyWorkTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(["good", "zweites"]);
    private readonly WatchedClock _clock;
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    public HeavyWorkTests()
    {
        _clock = new WatchedClock(_factory.Clock);
        _factory.ReplaceServices = services => services.AddSingleton<TimeProvider>(_clock);
    }

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("hallo")]
    [InlineData("")]
    public async Task Result_arrives_with_its_media_type(string text)
    {
        using var response = await Send(await Client(), "echo", body: Encoding.UTF8.GetBytes(text));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-test", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(text, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Das Programm liest die Eingabe nicht. Bei 5 MB ist es fort, bevor alles geschickt ist.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5_000_000)]
    public async Task Rejection_arrives_as_problem(int size)
        => await Rejects("reject", new byte[size], HttpStatusCode.UnsupportedMediaType, "Testablehnung");

    [Fact]
    public async Task Half_a_result_never_counts_as_finished()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("good", "halfway"));
        using var response = await (await Client()).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);

        await Assert.ThrowsAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("crash", 0)]
    [InlineData("crash", 5_000_000)]
    [InlineData("noise", 0)]
    public async Task Crash_is_explained(string mode, int size)
        => await Rejects(mode, new byte[size], HttpStatusCode.BadRequest, "Testabsturz");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Too_large_input_is_rejected(bool announced)
    {
        var data = new MemoryStream(new byte[10_000_001]);
        using HttpContent body = announced ? new StreamContent(data) : new UnknownLength(data);

        using var response = await (await Client()).PostAsync(Url("good", "echo"), body, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Testgrenze", await Detail(response));
    }

    [Fact]
    public async Task Program_sees_no_settings()
    {
        // Gibt es sonst nur im Container.
        Environment.SetEnvironmentVariable("ToolboxTest_Auth__ClientSecret", "geheim");

        using var response = await Send(await Client(), "env");

        var names = (await response.Content.ReadAsStringAsync(Ct)).Split('\n');
        Assert.Contains("TMPDIR", names);
        Assert.DoesNotContain("PATH", names, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(names, name => name.Contains("Auth", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Two_modules_take_turns()
    {
        var log = Path.Combine(_temp, "log");
        var client = await Client();

        var responses = await Task.WhenAll(Send(client, "log", log, "good"), Send(client, "log", log, "zweites"));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(["start", "end", "start", "end"], await File.ReadAllLinesAsync(log, Ct));
    }

    [Fact]
    public async Task Waiting_ends_after_30_seconds()
    {
        var client = await Client();
        var (first, path) = await Hold(client, "erstes");
        var second = Send(client, "echo", module: "zweites");
        await _clock.Waiting(2);

        _factory.Clock.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(200, Ct);
        Assert.False(second.IsCompleted);
        _factory.Clock.Advance(TimeSpan.FromSeconds(10));
        using var rejected = await second;
        await File.WriteAllTextAsync(path + ".go", "", Ct);
        using var finished = await first;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
        Assert.Equal("Die Toolbox ist gerade beschäftigt. Versuch es gleich noch einmal.", await Detail(rejected));
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
    }

    [Fact]
    public async Task Slow_program_is_stopped_after_90_seconds()
    {
        var client = await Client();
        var (slow, _) = await Hold(client, "langsam");

        _factory.Clock.Advance(TimeSpan.FromSeconds(80));
        await Task.Delay(200, Ct);
        Assert.False(slow.IsCompleted);
        _factory.Clock.Advance(TimeSpan.FromSeconds(10));
        using var stopped = await slow;
        using var next = await Send(client, "echo");

        Assert.Equal(HttpStatusCode.BadRequest, stopped.StatusCode);
        Assert.Equal("Testdauer", await Detail(stopped));
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    /// <summary>Cloudflare bricht nach 100 Sekunden ab, egal ob gewartet oder gerechnet wurde.</summary>
    [Fact]
    public async Task Waiting_counts_towards_the_90_seconds()
    {
        var client = await Client();
        var (first, firstPath) = await Hold(client, "erstes");
        var second = Hold(client, "zweites");
        await _clock.Waiting(2);
        _factory.Clock.Advance(TimeSpan.FromSeconds(20));
        await File.WriteAllTextAsync(firstPath + ".go", "", Ct);
        (await first).Dispose();
        var (slow, _) = await second;

        _factory.Clock.Advance(TimeSpan.FromSeconds(70));
        using var stopped = await slow;

        Assert.Equal("Testdauer", await Detail(stopped));
    }

    /// <summary>Sonst belegte ein Programm, das mittendrin hängt, den Platz für alle Module.</summary>
    [Fact]
    public async Task Program_stuck_after_its_first_output_is_stopped()
    {
        var client = await Client();
        var path = Path.Combine(_temp, "hängt");
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("good", "stuck", path));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        var body = await response.Content.ReadAsStreamAsync(Ct);
        await body.ReadExactlyAsync(new byte[10], Ct);
        var rest = body.ReadAsync(new byte[1], Ct).AsTask();

        // Mehrmals: Die Frist für das nächste Stück beginnt erst, wenn der Kern dieses verschickt hat.
        for (var i = 0; i < 5 && !rest.IsCompleted; i++)
        {
            _factory.Clock.Advance(TimeSpan.FromSeconds(90));
            await Task.WhenAny(rest, Task.Delay(500, Ct));
        }

        Assert.True(rest.IsCompleted, "Das Programm läuft noch.");
        await Assert.ThrowsAnyAsync<IOException>(() => rest);
        using var next = await Send(client, "echo");
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task Cancelled_waiting_does_not_block_the_next()
    {
        var client = await Client();
        var (first, path) = await Hold(client, "erstes");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = client.PostAsync(Url("zweites", "echo"), new ByteArrayContent([]), cancel.Token);
        await _clock.Waiting(2);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await File.WriteAllTextAsync(path + ".go", "", Ct);
        (await first).Dispose();
        using var next = await Send(client, "echo");

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    private Task<HttpClient> Client() => _factory.CreateTokenClient("anna", "good", "zweites");

    private static string Url(string module, string mode, string path = "")
        => $"/api/{module}/heavy?mode={mode}&path={Uri.EscapeDataString(path)}";

    private static Task<HttpResponseMessage> Send(
        HttpClient client, string mode, string path = "", string module = "good", byte[]? body = null)
        => client.PostAsync(Url(module, mode, path), new ByteArrayContent(body ?? []), Ct);

    /// <summary>Startet ein Programm, das den Platz belegt, bis es die Datei "path.go" gibt, und wartet, bis es läuft.</summary>
    private async Task<(Task<HttpResponseMessage> Response, string Path)> Hold(HttpClient client, string name)
    {
        var path = Path.Combine(_temp, name);
        var response = Send(client, "hold", path);
        while (!File.Exists(path))
        {
            if (response.IsCompleted)
                Assert.Fail($"Endete zu früh mit {(await response).StatusCode}.");
            await Task.Delay(20, Ct);
        }
        return (response, path);
    }

    private async Task Rejects(string mode, byte[] body, HttpStatusCode status, string message)
    {
        using var response = await Send(await Client(), mode, body: body);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await Detail(response));
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    /// <summary>
    /// Die Testuhr. Sie zählt mit, wie viele Aufgaben sich angestellt haben: Vorher darf ein Test sie nicht vorstellen.
    /// </summary>
    private sealed class WatchedClock(TimeProvider clock) : TimeProvider
    {
        private int _waiting;

        public async Task Waiting(int count)
        {
            while (Volatile.Read(ref _waiting) < count)
                await Task.Delay(20, Ct);
        }

        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override long GetTimestamp() => clock.GetTimestamp();

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override TimeZoneInfo LocalTimeZone => clock.LocalTimeZone;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = clock.CreateTimer(callback, state, dueTime, period);
            // So lange wartet eine Aufgabe höchstens.
            if (dueTime == TimeSpan.FromSeconds(30))
                Interlocked.Increment(ref _waiting);
            return timer;
        }
    }

    private sealed class UnknownLength(Stream data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => data.CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
