using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Toolbox.Client;

namespace Toolbox.Tests;

/// <summary>Der API-Client gegen den echten Kern; Störungen dazwischen sind nachgestellt.</summary>
public sealed class ClientTests : IDisposable
{
    private const int MiB = 1024 * 1024;

    private readonly ToolboxFactory _factory = new(["good", "snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Clock.GetUtcNow();

    [Theory]
    [InlineData("Grüße 👋\r\n")]
    [InlineData("\uFEFFmit BOM\r\n")]
    [InlineData("\n\n  ohne\rAnpassung\t\n")]
    [InlineData("vor\0nach")]
    [InlineData("{\"content\":\"kein JSON\"}")]
    public async Task Content_survives_the_round_trip(string content)
    {
        var client = await Session();

        var created = await client.CreateSnippetAsync(content, Ct);

        Assert.Equal(content, created.Content);
        Assert.Equal(content, await client.GetContentAsync(created.Id, Ct));
        Assert.Equal(content, await client.GetLatestContentAsync(Ct));
        // Auch gespeichert sind genau diese Bytes, nicht nur beim eigenen Zurücklesen.
        var raw = await (await _factory.CreateSessionClient("anna"))
            .GetByteArrayAsync($"/api/snippets/{created.Id}/raw", Ct);
        Assert.Equal(Encoding.UTF8.GetBytes(content), raw);
    }

    [Fact]
    public async Task Snippets_can_be_listed_changed_and_deleted()
    {
        var client = await Session();
        Assert.Null(await client.GetLatestContentAsync(Ct));
        var first = await client.CreateSnippetAsync("eins", Ct);
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await client.CreateSnippetAsync("zwei", Ct);

        var pinned = await client.UpdateSnippetAsync(first.Id, "Titel", true, Ct);
        var page = await client.ListSnippetsAsync(2, 1, Ct);
        var renamed = await client.UpdateSnippetAsync(first.Id, "", null, Ct);
        var released = await client.UpdateSnippetAsync(first.Id, null, false, Ct);

        Assert.Equal((Now, Now.AddDays(7), false), (second.CreatedAt, second.ExpiresAt, second.Pinned));
        Assert.Equal(("Titel", true, null), (pinned.Title, pinned.Pinned, pinned.ExpiresAt));
        Assert.Equal((2, 1, 2), (page.Page, page.PageSize, page.Total));
        Assert.Equal(
            new SnippetListItem(first.Id, "Titel", "eins", Now.AddSeconds(-1), null, true), Assert.Single(page.Items));
        Assert.Equal((null, true), (renamed.Title, renamed.Pinned));
        Assert.Equal((false, Now.AddDays(7)), (released.Pinned, released.ExpiresAt));

        await client.DeleteSnippetAsync(second.Id, Ct);

        Assert.Equal("eins", await client.GetLatestContentAsync(Ct));
        await Fails(ToolboxError.NotFound, () => client.GetContentAsync(second.Id, Ct));
        await Fails(ToolboxError.NotFound, () => client.DeleteSnippetAsync(second.Id, Ct));
    }

    [Fact]
    public async Task Tokens_can_be_created_listed_and_revoked()
    {
        var client = await Session();

        var created = await client.CreateTokenAsync("Laptop", ["snippets"], 30, TokenAccess.Api, Ct);
        var listed = Assert.Single(await client.ListTokensAsync(Ct));
        var withToken = WithToken(created.Token);
        await withToken.CreateSnippetAsync("vom Laptop", Ct);

        Assert.Equal((created.Id, "Laptop"), (listed.Id, listed.Name));
        Assert.Equal(TokenAccess.Api, listed.Access);
        Assert.Equal(["snippets"], listed.Modules);
        Assert.Equal((Now, Now.AddDays(30)), (listed.CreatedAt, listed.ExpiresAt));
        Assert.Equal(listed.ExpiresAt, created.ExpiresAt);
        Assert.Equal("vom Laptop", await client.GetLatestContentAsync(Ct));
        Assert.DoesNotContain(created.Token, created.ToString());

        await client.RevokeTokenAsync(created.Id, Ct);

        Assert.Empty(await client.ListTokensAsync(Ct));
        await Fails(ToolboxError.NotSignedIn, () => withToken.GetLatestContentAsync(Ct));
        await Fails(ToolboxError.NotFound, () => client.RevokeTokenAsync(created.Id, Ct));
    }

    [Fact]
    public async Task User_and_modules_are_known_until_logout()
    {
        var client = await Session();

        Assert.Equal("anna", (await client.GetMeAsync(Ct)).Name);
        Assert.Equal(
            [new ModuleInfo("good", true), new ModuleInfo("snippets", true, Name: "Snippets", Version: PackageModules.Version("snippets"), HasPage: true)],
            (await client.GetModulesAsync(Ct)).OrderBy(m => m.Id));

        await client.LogoutAsync(Ct);

        await Fails(ToolboxError.NotSignedIn, () => client.GetMeAsync(Ct));
        // Etwa in einem zweiten Tab: ohne Weiterleitung, denn die wäre schon ein neuer Login-Versuch.
        await Fails(ToolboxError.NotSignedIn, () => client.LogoutAsync(Ct));
    }

    [Fact]
    public async Task Modules_can_be_listed_with_a_token()
    {
        var client = new ToolboxClient(await _factory.CreateTokenClient("anna", "snippets"));

        Assert.Contains(new ModuleInfo("snippets", true), await client.GetModulesAsync(Ct));
    }

    [Fact]
    public async Task Token_for_another_module_is_forbidden()
    {
        var client = new ToolboxClient(await _factory.CreateTokenClient("anna", "good"));

        await Fails(ToolboxError.Forbidden, () => client.GetLatestContentAsync(Ct));
        await Fails(ToolboxError.Forbidden, () => client.LogoutAsync(Ct));
    }

    [Fact]
    public async Task Rejected_input_carries_the_text_of_the_api()
    {
        var client = await Session();
        var snippet = await client.CreateSnippetAsync("x", Ct);

        Assert.Equal("Der Inhalt darf nicht leer sein.",
            (await Fails(ToolboxError.Rejected, () => client.CreateSnippetAsync("", Ct))).Message);
        Assert.Equal("Erlaubt sind höchstens 200 Zeichen.",
            (await Fails(ToolboxError.Rejected,
                () => client.UpdateSnippetAsync(snippet.Id, new string('t', 201), null, Ct))).Message);
        Assert.Equal("Ein Snippet darf höchstens 1 MiB Text enthalten.",
            (await Fails(ToolboxError.Rejected,
                () => client.CreateSnippetAsync(new string('a', MiB + 1), Ct))).Message);
        // Mehrere Fehler zugleich stehen alle in der Meldung.
        var token = await Fails(ToolboxError.Rejected, () => client.CreateTokenAsync("", ["snippets"], 366, TokenAccess.Api, Ct));
        Assert.Equal("Ein Name ist erforderlich. Erlaubt sind 1 bis 365 Tage.", token.Message);
    }

    [Fact]
    public async Task Mcp_info_names_the_port()
        => Assert.Equal(new McpInfo(true, 8081), await (await Session()).GetMcpInfoAsync(Ct));

    [Theory]
    [InlineData(TokenAccess.AgentRead)]
    [InlineData(TokenAccess.AgentWrite)]
    public async Task Agent_tokens_keep_their_right(TokenAccess access)
    {
        var client = await Session();

        await client.CreateTokenAsync("Agent", ["snippets"], 30, access, Ct);

        Assert.Equal(access, Assert.Single(await client.ListTokensAsync(Ct)).Access);
    }

    [Fact]
    public async Task Full_storage_is_rejected_with_the_text_of_the_api()
    {
        var client = await Session();
        var large = new string('a', MiB);
        for (var i = 0; i < 100; i++)
            await client.CreateSnippetAsync(large, Ct);

        var error = await Fails(ToolboxError.Rejected, () => client.CreateSnippetAsync("noch eins", Ct));

        Assert.StartsWith("Je Nutzer sind höchstens 1.000 Snippets", error.Message);
    }

    /// <summary>Ein halbes Emoji würde sonst still zu einem anderen Zeichen.</summary>
    [Fact]
    public async Task Text_that_is_no_valid_unicode_is_rejected()
    {
        var client = await Session();

        await Fails(ToolboxError.Rejected, () => client.CreateSnippetAsync("halb \uD83D", Ct));

        Assert.Null(await client.GetLatestContentAsync(Ct));
    }

    [Fact]
    public async Task Too_many_wrong_tokens_are_reported_as_such()
    {
        var client = WithToken("tbx_falsch");
        for (var i = 0; i < 10; i++)
            await Fails(ToolboxError.NotSignedIn, () => client.GetLatestContentAsync(Ct));

        await Fails(ToolboxError.TooManyRequests, () => client.GetLatestContentAsync(Ct));
    }

    [Fact]
    public async Task Network_error_is_unreachable()
    {
        var client = Stub((_, _) => throw new HttpRequestException("Connection refused"));

        await Fails(ToolboxError.Unreachable, () => client.GetMeAsync(Ct));
        await Fails(ToolboxError.Unreachable, () => client.CreateSnippetAsync("x", Ct));
        await Fails(ToolboxError.Unreachable, () => client.LogoutAsync(Ct));
    }

    [Fact]
    public async Task Connection_lost_while_reading_is_unreachable()
    {
        var client = Stub((_, _) => Task.FromResult(new HttpResponseMessage
        {
            Content = new StreamContent(new BrokenStream())
            {
                Headers = { ContentType = MediaTypeHeaderValue.Parse("text/plain; charset=utf-8") },
            },
        }));

        await Fails(ToolboxError.Unreachable, () => client.GetLatestContentAsync(Ct));
    }

    [Fact]
    public async Task Timeout_is_unreachable_but_cancelling_stays_cancelling()
    {
        var client = Stub(Never, timeout: TimeSpan.FromMilliseconds(50));
        await Fails(ToolboxError.Unreachable, () => client.GetMeAsync(Ct));

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = Stub(Never).GetMeAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        static async Task<HttpResponseMessage> Never(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException();
        }
    }

    /// <summary>So antwortet zum Beispiel eine Anmeldeseite, die ein Proxy davorschaltet.</summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, "text/html")]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.Redirect, null)]
    [InlineData(HttpStatusCode.InternalServerError, "text/html")]
    public async Task Answer_that_is_not_the_api_is_unexpected(HttpStatusCode status, string? type)
    {
        var client = Answer(status, type, "<html>geheim</html>");
        Func<Task>[] calls =
        [
            () => client.GetMeAsync(Ct), () => client.GetModulesAsync(Ct), () => client.ListSnippetsAsync(1, 5, Ct),
            () => client.CreateSnippetAsync("x", Ct), () => client.GetContentAsync(Guid.Empty, Ct),
            () => client.GetLatestContentAsync(Ct), () => client.UpdateSnippetAsync(Guid.Empty, "x", null, Ct),
            () => client.DeleteSnippetAsync(Guid.Empty, Ct), () => client.ListTokensAsync(Ct),
            () => client.CreateTokenAsync("x", ["snippets"], 1, TokenAccess.Api, Ct), () => client.RevokeTokenAsync(Guid.Empty, Ct),
            () => client.LogoutAsync(Ct),
        ];

        foreach (var call in calls)
            Assert.DoesNotContain("geheim", (await Fails(ToolboxError.Unexpected, call)).ToString());
    }

    /// <summary>So antwortet der Proxy, während die Toolbox neu startet.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Proxy_without_a_running_toolbox_is_unreachable(HttpStatusCode status)
    {
        await Fails(ToolboxError.Unreachable, () => Answer(status, "text/html", "<html>").GetMeAsync(Ct));
        await Fails(ToolboxError.Unreachable, () => Answer(status, "text/html", "<html>").LogoutAsync(Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"items\":null,\"page\":1,\"pageSize\":1,\"total\":0}")]
    public async Task Json_of_another_shape_is_unexpected(string json)
    {
        await Fails(ToolboxError.Unexpected,
            () => Answer(HttpStatusCode.OK, "application/json", json).ListSnippetsAsync(1, 1, Ct));
    }

    /// <summary>Unter einer falschen Adresse gibt es nicht "noch keine Snippets".</summary>
    [Fact]
    public async Task Missing_page_of_another_server_is_no_empty_list()
    {
        await Fails(ToolboxError.NotFound,
            () => Answer(HttpStatusCode.NotFound, "text/html", "<html></html>").GetLatestContentAsync(Ct));
    }

    /// <summary>Ein Proxy lehnt mit eigener Seite ab; dann hilft nur ein eigener Text.</summary>
    [Theory]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, ToolboxError.Rejected)]
    [InlineData(HttpStatusCode.TooManyRequests, ToolboxError.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden, ToolboxError.Forbidden)]
    public async Task Refusal_without_problem_details_has_an_own_text(HttpStatusCode status, ToolboxError expected)
    {
        var html = await Fails(expected, () => Answer(status, "text/html", "<html>").GetMeAsync(Ct));
        var broken = await Fails(expected, () => Answer(status, "application/problem+json", "[").GetMeAsync(Ct));
        // Der Titel ist immer englisch.
        var title = await Fails(expected,
            () => Answer(status, "application/problem+json", "{\"title\":\"Nope\"}").GetMeAsync(Ct));

        Assert.EndsWith(".", html.Message);
        Assert.Equal(html.Message, broken.Message);
        Assert.Equal(html.Message, title.Message);
    }

    /// <summary>Die Desktop-App verbindet sich auch mit einem Kern, der noch keine Admins kennt.</summary>
    [Fact]
    public async Task Me_from_an_older_toolbox_is_readable()
    {
        var id = Guid.NewGuid();
        var client = Answer(HttpStatusCode.OK, "application/json", $$"""{"id":"{{id}}","name":"anna"}""");

        Assert.Equal(new Me(id, "anna"), await client.GetMeAsync(Ct));
        Assert.False((await client.GetMeAsync(Ct)).Admin);
    }

    private async Task<ToolboxClient> Session() => new(await _factory.CreateSessionClient("anna"));

    private ToolboxClient WithToken(string token)
    {
        var http = _factory.CreateAnonymousClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new ToolboxClient(http);
    }

    private static async Task<ToolboxException> Fails(ToolboxError expected, Func<Task> call)
    {
        var error = await Assert.ThrowsAsync<ToolboxException>(call);
        Assert.Equal(expected, error.Error);
        Assert.NotEmpty(error.Message);
        return error;
    }

    private static ToolboxClient Answer(HttpStatusCode status, string? type, string body) => Stub((_, _) =>
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = type is null ? null : new MediaTypeHeaderValue(type);
        return Task.FromResult(new HttpResponseMessage(status) { Content = content });
    });

    private static ToolboxClient Stub(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer, TimeSpan? timeout = null)
        => new(new HttpClient(new StubHandler(answer))
        {
            BaseAddress = new Uri("https://toolbox.test"),
            Timeout = timeout ?? TimeSpan.FromSeconds(100),
        });

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => answer(request, ct);
    }

    private sealed class BrokenStream : MemoryStream
    {
        public BrokenStream() : base([1, 2, 3])
        {
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => throw new IOException("Verbindung getrennt");

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
            => throw new IOException("Verbindung getrennt");
    }
}
