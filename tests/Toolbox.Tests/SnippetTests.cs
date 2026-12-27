using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Toolbox.Tests;

public sealed class SnippetTests : IDisposable
{
    private const string Url = "/api/snippets";
    private const int MiB = 1024 * 1024;

    private readonly ToolboxFactory _factory = new(["snippets"]);

    public void Dispose() => _factory.Dispose();

    // Bewusst nachgebaut statt aus dem Modul referenziert: das prüft die Form der API.
    private sealed record CreateSnippet(string Content, string? Title, bool Pinned, DateTime? ExpiresAt);

    private sealed record UpdateSnippet(string? Title, bool? Pinned, DateTime? ExpiresAt);

    private sealed record SnippetDto(
        Guid Id, string? Title, string Content, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);

    private sealed record SnippetListItem(
        Guid Id, string? Title, string Preview, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);

    private sealed record SnippetPage(SnippetListItem[] Items, int Page, int PageSize, int Total);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTime Now => _factory.Clock.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task Post_text_then_latest_raw_returns_same_text()
    {
        var first = await Client();
        var second = await Client();

        var response = await PostText(first, "von hier nach dort");
        var created = await Read<SnippetDto>(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"{Url}/{created.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal("von hier nach dort", await second.GetStringAsync($"{Url}/latest/raw", Ct));
        Assert.Equal(created, await second.GetFromJsonAsync<SnippetDto>(response.Headers.Location, Ct));
    }

    [Theory]
    [InlineData("Grüße 👋\r\n")]
    [InlineData("\uFEFFmit BOM\r\n")]
    [InlineData("ohne Zeilenende")]
    [InlineData("  \t\n\n")]
    [InlineData("vor\0nach")]
    [InlineData("vor\0nach", 5000)]
    public async Task Raw_is_byte_identical(string content, int more = 0)
    {
        content += new string('ä', more);
        var client = await Client();
        var bytes = Encoding.UTF8.GetBytes(content);

        var text = await Read<SnippetDto>(await client.PostAsync(Url, Body(bytes, "text/plain; charset=utf-8"), Ct));
        var json = await Create(client, new CreateSnippet(content, null, false, null));

        Assert.Equal(bytes, await client.GetByteArrayAsync($"{Url}/{text.Id}/raw", Ct));
        Assert.Equal(bytes, await client.GetByteArrayAsync($"{Url}/{json.Id}/raw", Ct));
    }

    [Fact]
    public async Task Post_json_with_title_and_pin()
    {
        var client = await Client();

        var pinned = await Create(client, new CreateSnippet("Inhalt", "Titel", true, null));
        var expiring = await Create(client, new CreateSnippet("Inhalt", "", false, Now.AddHours(1)));
        var stored = await client.GetFromJsonAsync<SnippetDto>($"{Url}/{pinned.Id}", Ct);

        Assert.Equal(("Titel", true, (DateTime?)null), (stored!.Title, stored.Pinned, stored.ExpiresAt));
        Assert.Equal((null, false, (DateTime?)Now.AddHours(1)), (expiring.Title, expiring.Pinned, expiring.ExpiresAt));
    }

    [Fact]
    public async Task Raw_is_text_plain_with_nosniff()
    {
        var client = await Client();
        var created = await Read<SnippetDto>(await PostText(client, "<script>alert(1)</script>"));

        foreach (var url in new[] { $"{Url}/{created.Id}/raw", $"{Url}/latest/raw" })
        {
            var response = await client.GetAsync(url, Ct);

            Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Fact]
    public async Task List_is_newest_first_and_paged()
    {
        var client = await Client();
        for (var i = 0; i < 51; i++)
        {
            await Create(client, new CreateSnippet($"{i}", null, false, null));
            _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        var first = await List(client, "");
        var second = await List(client, "?page=2");
        var small = await List(client, "?page=2&pageSize=2");
        var beyond = await List(client, $"?page={int.MaxValue}&pageSize=200");

        Assert.Equal((1, 50, 51, 50), (first.Page, first.PageSize, first.Total, first.Items.Length));
        Assert.Equal(("50", "1"), (first.Items[0].Preview, first.Items[^1].Preview));
        Assert.Equal("0", Assert.Single(second.Items).Preview);
        Assert.Equal(["48", "47"], small.Items.Select(item => item.Preview));
        Assert.Empty(beyond.Items);
        foreach (var query in new[] { "?pageSize=201", "?pageSize=0", "?page=0", "?page=x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + query, Ct)).StatusCode);
    }

    [Theory]
    [InlineData(199, "👋", 199)]
    [InlineData(198, "👋", 200)]
    [InlineData(195, "👨‍👩‍👧", 195)]
    [InlineData(300, "👋", 200)]
    public async Task Preview_has_at_most_200_chars_and_keeps_emoji_whole(int before, string emoji, int expected)
    {
        var client = await Client();
        var content = new string('a', before) + emoji + "Ende";
        await PostText(client, content);

        var preview = Assert.Single((await List(client, "")).Items).Preview;

        Assert.Equal(content[..expected], preview);
    }

    [Fact]
    public async Task Foreign_snippet_returns_404()
    {
        var anna = await Client();
        var ben = await Client("ben");
        var created = await Create(anna, new CreateSnippet("privat", null, false, null));
        var url = $"{Url}/{created.Id}";

        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{url}/raw", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{Url}/latest/raw", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Patch(ben, created.Id, new UpdateSnippet("x", true, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync(url, Ct)).StatusCode);
        Assert.Equal(0, (await List(ben, "")).Total);
        Assert.Equal(created, await anna.GetFromJsonAsync<SnippetDto>(url, Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anna.GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Latest_without_snippets_returns_404()
    {
        var client = await Client();

        var response = await client.GetAsync($"{Url}/latest/raw", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Default_expiry_is_7_days_and_expired_is_invisible()
    {
        var client = await Client();
        var byDefault = await Create(client, new CreateSnippet("Standard", null, false, null));
        Assert.Equal(Now.AddDays(7), byDefault.ExpiresAt);
        await client.DeleteAsync($"{Url}/{byDefault.Id}", Ct);
        // Unter einer Stunde, damit das Aufräumen des Kerns nicht dazwischenkommt.
        var created = await Create(client, new CreateSnippet("kurzlebig", null, false, Now.AddMinutes(30)));
        var url = $"{Url}/{created.Id}";

        _factory.Clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url, Ct)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{url}/raw", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Url}/latest/raw", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Patch(client, created.Id, new UpdateSnippet(null, true, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(url, Ct)).StatusCode);
        var page = await List(client, "");
        Assert.Equal((0, 0), (page.Total, page.Items.Length));
        Assert.Equal(1, await StoredCount());
    }

    [Fact]
    public async Task Cleanup_deletes_expired_but_not_pinned()
    {
        var client = await Client();
        await Create(client, new CreateSnippet("läuft ab", null, false, null));
        var pinned = await Create(client, new CreateSnippet("bleibt", null, true, null));
        var later = await Create(client, new CreateSnippet("noch gültig", null, false, Now.AddDays(30)));
        _factory.Clock.Advance(TimeSpan.FromDays(8));

        await _factory.RunCleanup("snippets");

        Assert.Equal(2, await StoredCount());
        Assert.Equal([later.Id, pinned.Id], (await List(client, "")).Items.Select(item => item.Id).Order().Reverse());
    }

    [Fact]
    public async Task Pin_clears_expiry_and_unpin_restarts_7_days()
    {
        var client = await Client();
        var id = (await Create(client, new CreateSnippet("x", "alt", false, null))).Id;

        var pinned = await Updated(client, id, new UpdateSnippet(null, true, null));
        _factory.Clock.Advance(TimeSpan.FromDays(10));
        var renamed = await Updated(client, id, new UpdateSnippet("neu", null, null));
        var expiryWhilePinned = await Patch(client, id, new UpdateSnippet(null, null, Now.AddDays(1)));
        var unpinned = await Updated(client, id, new UpdateSnippet("", false, null));
        _factory.Clock.Advance(TimeSpan.FromDays(1));
        var unchanged = await Updated(client, id, new UpdateSnippet(null, false, null));
        var moved = await Updated(client, id, new UpdateSnippet(null, null, Now.AddDays(2)));
        await Updated(client, id, new UpdateSnippet(null, true, null));
        var chosen = await Updated(client, id, new UpdateSnippet(null, false, Now.AddDays(3)));

        Assert.Equal((true, (DateTime?)null, "alt"), (pinned.Pinned, pinned.ExpiresAt, pinned.Title));
        Assert.Equal((true, "neu"), (renamed.Pinned, renamed.Title));
        Assert.Equal(HttpStatusCode.BadRequest, expiryWhilePinned.StatusCode);
        Assert.Equal((false, (DateTime?)Now.AddDays(6), null), (unpinned.Pinned, unpinned.ExpiresAt, unpinned.Title));
        Assert.Equal(unpinned, unchanged);
        Assert.Equal(Now.AddDays(2), moved.ExpiresAt);
        Assert.Equal((false, (DateTime?)Now.AddDays(3)), (chosen.Pinned, chosen.ExpiresAt));
        Assert.Equal(chosen, await client.GetFromJsonAsync<SnippetDto>($"{Url}/{id}", Ct));
    }

    [Fact]
    public async Task Invalid_input_returns_400()
    {
        var client = await Client();
        var past = Now.AddSeconds(-1);
        var future = Now.AddDays(1);
        var existing = await Create(client, new CreateSnippet("bleibt so", null, false, null));
        const string secret = "streng-geheim";

        byte[][] invalid =
        [
            [], Encoding.UTF8.GetBytes(secret).Append((byte)0xFF).ToArray(),
        ];
        foreach (var bytes in invalid)
            await AssertRejected(await client.PostAsync(Url, Body(bytes, "text/plain"), Ct));

        string[] json =
        [
            "", "null", "[]", $"{{\"content\":\"{secret}\"", "{}", "{\"content\":\"\"}", "{\"content\":null}",
            $"{{\"content\":\"{secret}\\uD800\"}}", $"{{\"content\":\"\\uDC00{secret}\"}}",
            $"{{\"content\":\"{secret}\",\"title\":\"\\uD800\"}}",
            $"{{\"content\":\"{secret}\",\"expiresAt\":\"{past:O}\"}}",
            $"{{\"content\":\"{secret}\",\"pinned\":true,\"expiresAt\":\"{future:O}\"}}",
        ];
        foreach (var body in json)
            await AssertRejected(await client.PostAsync(Url, Body(Encoding.UTF8.GetBytes(body), "application/json"), Ct));
        await AssertRejected(await client.PostAsync(
            Url, Body([.. "{\"content\":\""u8, 0xFF, .. "\"}"u8], "application/json"), Ct));

        await AssertRejected(await Patch(client, existing.Id, new UpdateSnippet(null, null, past)));
        await AssertRejected(await Patch(client, existing.Id, new UpdateSnippet(null, true, future)));
        await AssertRejected(await client.PatchAsync(
            $"{Url}/{existing.Id}", Body("{\"title\":\"\\uD800\"}"u8.ToArray(), "application/json"), Ct));

        Assert.Equal(1, await StoredCount());
        Assert.Equal(existing, await client.GetFromJsonAsync<SnippetDto>($"{Url}/{existing.Id}", Ct));
        Assert.DoesNotContain(secret, string.Join('\n', _factory.LogMessages));

        async Task AssertRejected(HttpResponseMessage response)
        {
            var problem = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{response.StatusCode}: {problem}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.DoesNotContain(secret, problem);
        }
    }

    [Theory]
    [InlineData("a", MiB)]
    [InlineData("ü", MiB / 2)]
    // Escapes vergrößern den JSON-Text, entscheidend ist der Inhalt.
    [InlineData("\u0001", MiB)]
    public async Task Exactly_1_MiB_is_accepted_and_one_byte_more_is_413(string unit, int count)
    {
        var client = await Client();
        var content = string.Concat(Enumerable.Repeat(unit, count));

        var text = await PostText(client, content);
        var json = await client.PostAsJsonAsync(Url, new CreateSnippet(content, null, false, null), Ct);
        var textTooLarge = await PostText(client, content + "a");
        var jsonTooLarge = await client.PostAsJsonAsync(Url, new CreateSnippet(content + "a", null, false, null), Ct);

        Assert.Equal(HttpStatusCode.Created, text.StatusCode);
        Assert.Equal(HttpStatusCode.Created, json.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, textTooLarge.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, jsonTooLarge.StatusCode);
        Assert.Equal(MiB, (await client.GetByteArrayAsync($"{Url}/latest/raw", Ct)).Length);
    }

    [Fact]
    public async Task Json_body_over_8_MiB_is_413()
    {
        var client = await Client();
        var body = Encoding.UTF8.GetBytes("{\"content\":\"a\"}".PadRight(8 * MiB + 1));

        var response = await client.PostAsync(Url, Body(body, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Title_has_at_most_200_characters()
    {
        var client = await Client();
        var longest = new string('t', 200);

        var created = await Create(client, new CreateSnippet("x", longest, false, null));
        var post = await client.PostAsJsonAsync(Url, new CreateSnippet("x", longest + "t", false, null), Ct);
        var patch = await Patch(client, created.Id, new UpdateSnippet(longest + "t", null, null));

        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        Assert.Equal(created, await client.GetFromJsonAsync<SnippetDto>($"{Url}/{created.Id}", Ct));
        Assert.Equal(1, await StoredCount());
    }

    [Fact]
    public async Task At_most_1000_snippets_per_user_even_in_parallel()
    {
        var client = await Client();
        await Fill(client, 990);

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => PostText(client, $"{i}")));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var rejected = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();
        Assert.Equal(20, rejected.Count);
        Assert.Equal("application/problem+json", rejected[0].Content.Headers.ContentType?.MediaType);
        Assert.Contains("1.000 Snippets", await rejected[0].Content.ReadAsStringAsync(Ct));
        Assert.Equal(1000, await StoredCount());
        // Die Grenze gilt je Nutzer, und nach dem Löschen ist wieder Platz.
        await Create(await Client("ben"), new CreateSnippet("x", null, false, null));
        var latest = (await List(client, "?pageSize=1")).Items[0].Id;
        await client.DeleteAsync($"{Url}/{latest}", Ct);
        Assert.Equal(HttpStatusCode.Created, (await PostText(client, "x")).StatusCode);
    }

    [Fact]
    public async Task At_most_100_MiB_of_utf8_per_user()
    {
        var client = await Client();
        // Zwei Bytes je Zeichen: gezählt werden Bytes.
        var half = new string('ü', MiB / 2);
        for (var i = 0; i < 99; i++)
            Assert.Equal(HttpStatusCode.Created, (await PostText(client, half)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostText(client, half[1..])).StatusCode);

        var tooMuch = await PostText(client, "abc");
        var fits = await PostText(client, "ab");
        var full = await PostText(client, "a");

        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        Assert.Contains("100 MiB", await tooMuch.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, fits.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
    }

    [Fact]
    public async Task Full_storage_drops_only_own_expired_snippets()
    {
        var client = await Client();
        var ben = await Client("ben");
        var soon = Now.AddMinutes(30);
        await Create(ben, new CreateSnippet("bens", null, false, soon));
        var pinned = await Create(client, new CreateSnippet("bleibt", null, true, null));
        await Fill(client, 999, soon);
        Assert.Equal(HttpStatusCode.Conflict, (await PostText(client, "voll")).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromMinutes(30));

        var response = await PostText(client, "neu");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["neu", "bleibt"], (await List(client, "")).Items.Select(item => item.Preview));
        Assert.Equal(pinned, await client.GetFromJsonAsync<SnippetDto>($"{Url}/{pinned.Id}", Ct));
        // Die beiden und das abgelaufene von Ben.
        Assert.Equal(3, await StoredCount());
    }

    private static Task Fill(HttpClient client, int count, DateTime? expiresAt = null) => Parallel.ForAsync(
        0, count, Ct, async (i, _) => await Create(client, new CreateSnippet($"{i}", null, false, expiresAt)));

    [Theory]
    [InlineData(null)]
    [InlineData("application/octet-stream")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("text/html")]
    [InlineData("text/plain; charset=iso-8859-1")]
    [InlineData("application/json; charset=utf-16")]
    public async Task Other_content_type_returns_415(string? contentType)
    {
        var client = await Client();
        var id = (await Create(client, new CreateSnippet("x", null, false, null))).Id;

        var post = await client.PostAsync(Url, Body("{\"content\":\"x\"}"u8.ToArray(), contentType), Ct);
        var patch = await client.PatchAsync($"{Url}/{id}", Body("{}"u8.ToArray(), contentType), Ct);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, post.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, patch.StatusCode);
    }

    [Fact]
    public async Task Fifty_parallel_posts_all_succeed()
    {
        var client = await Client();

        var responses = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => PostText(client, $"{i}")));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(50, await StoredCount());
    }

    /// <summary>Sonst läse jede Anfrage zum Anlegen alle Inhalte des Nutzers.</summary>
    [Theory]
    [InlineData("SELECT SUM(Size) FROM snippets_snippets WHERE UserId = 'u'")]
    [InlineData("SELECT COUNT(*) FROM snippets_snippets WHERE UserId = 'u'")]
    public async Task Snippet_usage_is_answered_by_an_index(string sql)
    {
        await Create(await Client(), new CreateSnippet("x", null, false, null));
        await using var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {sql}";
        await using var plan = await command.ExecuteReaderAsync(Ct);

        Assert.True(await plan.ReadAsync(Ct));
        Assert.Contains("USING COVERING INDEX", plan.GetString(3));
    }

    private string DatabaseFile => Path.Combine(_factory.ModulesDirectory, "snippets", "data", "module.db");

    private Task<HttpClient> Client(string name = "anna") => _factory.CreateTokenClient(name, "snippets");

    private static ByteArrayContent Body(byte[] bytes, string? contentType)
    {
        var content = new ByteArrayContent(bytes);
        if (contentType is not null)
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    private static Task<HttpResponseMessage> PostText(HttpClient client, string text)
        => client.PostAsync(Url, Body(Encoding.UTF8.GetBytes(text), "text/plain"), Ct);

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task<SnippetDto> Create(HttpClient client, CreateSnippet request)
        => await Read<SnippetDto>(await client.PostAsJsonAsync(Url, request, Ct));

    private static Task<HttpResponseMessage> Patch(HttpClient client, Guid id, UpdateSnippet request)
        => client.PatchAsJsonAsync($"{Url}/{id}", request, Ct);

    private static async Task<SnippetDto> Updated(HttpClient client, Guid id, UpdateSnippet request)
        => await Read<SnippetDto>(await Patch(client, id, request));

    private static async Task<SnippetPage> List(HttpClient client, string query)
        => (await client.GetFromJsonAsync<SnippetPage>(Url + query, Ct))!;

    private async Task<long> StoredCount()
    {
        await using var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM snippets_snippets";
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
