using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Share;

namespace Toolbox.Tests;

/// <summary>Der Kern hält den ganzen Body im Speicher. Damit darf ihn niemand ohne Anmeldung lahmlegen.</summary>
public sealed class PublicBodyTests : IDisposable
{
    private const int Max = 1_000_000;

    private readonly ToolboxFactory _factory = new()
    {
        Share = true, Packages = ["probe"], Manifest = json => PublicPackage.Set(json, "GET /s/{key}", $"POST /s/{{key}} {Max}"),
    };
    private int _sender;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PublicBodies Bodies => _factory.Services.GetRequiredService<PublicBodies>();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task A_body_that_never_ends_is_dropped_after_30_seconds()
    {
        var body = new SlowBody(999_000, 1000);
        var sending = Send(body);
        await Until(() => Bodies.Held > 999_000);

        _factory.Clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(100, Ct);
        Assert.False(sending.IsCompleted);
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));

        var response = await sending.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(HttpStatusCode.RequestTimeout, response.StatusCode);
        Assert.True(response.Headers.ConnectionClose);
        Assert.Contains("Die Anfrage hat zu lange gedauert.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal((0, 0), (Bodies.Held, _factory.Counts.Public));
    }

    [Fact]
    public async Task All_bodies_together_stay_below_the_limit()
    {
        List<(SlowBody Body, Task<HttpResponseMessage> Sending)> held = [];
        for (var i = 1; i <= 16; i++)
        {
            var body = new SlowBody(999_000, 1000);
            held.Add((body, Send(body)));
            await Until(() => Bodies.Held == i * (long)Max);
        }

        var refused = await Send(new SlowBody(999_000, 1000)).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), refused.Headers.RetryAfter?.Delta);
        Assert.True(refused.Headers.ConnectionClose);
        Assert.Contains("Das ist gerade nicht erreichbar.", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(16 * (long)Max, Bodies.Held);
        // Wer nur einen Link öffnet, merkt davon nichts.
        Assert.Equal(HttpStatusCode.OK, (await Send(null)).StatusCode);

        foreach (var (body, _) in held)
            body.Finish();
        foreach (var (_, sending) in held)
            Assert.Equal(HttpStatusCode.OK, (await sending).StatusCode);
        Assert.Equal(0, Bodies.Held);
    }

    /// <summary>Sonst genügte ein einziger, damit niemand sonst etwas schicken kann.</summary>
    [Fact]
    public async Task One_sender_cannot_take_all_the_space()
    {
        const string greedy = "2001:db8::1";
        List<(SlowBody Body, Task<HttpResponseMessage> Sending)> held = [];
        for (var i = 1; i <= 3; i++)
        {
            var body = new SlowBody(999_000, 1000);
            held.Add((body, Send(body, sender: greedy)));
            await Until(() => Bodies.Held == i * (long)Max);
        }

        // Dasselbe Netz ist derselbe Absender, wie bei den 60 Anfragen je Minute.
        var refused = await Send(new SlowBody(999_000, 1000), sender: "2001:db8::2").WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), refused.Headers.RetryAfter?.Delta);
        Assert.Equal(1, Bodies.Senders);
        Assert.Equal(HttpStatusCode.OK, (await Send(new ByteArrayContent(new byte[Max]))).StatusCode);

        foreach (var (body, _) in held)
            body.Finish();
        foreach (var (_, sending) in held)
            Assert.Equal(HttpStatusCode.OK, (await sending).StatusCode);
        Assert.Equal((0, 0), (Bodies.Held, Bodies.Senders));
    }

    /// <summary>Wie lange das Modul danach rechnet oder der Besucher liest, zählt nicht.</summary>
    [Fact]
    public async Task The_space_is_free_once_the_module_has_the_body()
    {
        var sending = Send(new ByteArrayContent(new byte[5000]), "wartet");
        await Until(() => _factory.Counts.Waiting == 1);
        await Until(() => Bodies.Held == 0);
        Assert.False(sending.IsCompleted);
        _factory.Clock.Advance(TimeSpan.FromSeconds(30));
        await sending;
    }

    /// <summary>Belegt ist, was ankam. Sonst sperrte schon eine Längenangabe alle anderen aus.</summary>
    [Fact]
    public async Task Announced_bytes_do_not_count()
    {
        var body = new SlowBody(10, Max - 10) { Announce = true };
        var sending = Send(body);
        await Until(() => Bodies.Held > 0);
        Assert.Equal(4096, Bodies.Held);
        body.Finish();
        Assert.Equal(HttpStatusCode.OK, (await sending).StatusCode);
    }

    [Theory]
    [InlineData("fertig", "abc", 200)]
    [InlineData("fertig", "fehlt", 404)]
    [InlineData("fertig", "absturz", 503)]
    [InlineData("zu groß", "abc", 413)]
    [InlineData("frist", "abc", 408)]
    [InlineData("abbruch", "abc", 0)]
    public async Task The_space_is_always_given_back(string how, string key, int status)
    {
        using var visitor = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var body = new SlowBody(5000, how == "zu groß" ? Max : 10);
        var sending = Send(body, key, visitor.Token);
        await Until(() => Bodies.Held > 5000);

        if (how == "abbruch")
            await visitor.CancelAsync();
        else if (how == "frist")
            _factory.Clock.Advance(TimeSpan.FromSeconds(30));
        else
            body.Finish();

        if (status == 0)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        else
            Assert.Equal(status, (int)(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct)).StatusCode);
        await Until(() => Bodies.Held == 0);
    }

    private async Task<HttpResponseMessage> Send(HttpContent? body, string key = "abc", CancellationToken? visitor = null, string? sender = null)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"/s/{key}") { Content = body };
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, sender ?? $"203.0.113.{++_sender}");
        return await _factory.CreatePublicClient().SendAsync(request, visitor ?? Ct);
    }

    private static async Task Until(Func<bool> reached)
    {
        for (var i = 0; i < 1000 && !reached(); i++)
            await Task.Delay(10, Ct);
        Assert.True(reached());
    }

    /// <summary>Schickt den Anfang sofort und den Rest erst nach <see cref="Finish"/>.</summary>
    private sealed class SlowBody(int first, int rest) : HttpContent
    {
        private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Announce { get; init; }

        public void Finish() => _finish.TrySetResult();

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await stream.WriteAsync(new byte[first], ct);
            await stream.FlushAsync(ct);
            await _finish.Task.WaitAsync(ct);
            await stream.WriteAsync(new byte[rest], ct);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = first + rest;
            return Announce;
        }
    }
}
