using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Toolbox.Host.Maintenance;

namespace Toolbox.Tests;

public sealed class DateienTests : IDisposable
{
    private const string Url = "/api/dateien";
    private const long Megabyte = 1024 * 1024;

    private readonly ToolboxFactory _factory = new(["good", "dateien"]);
    private long _free = 100_000 * Megabyte;

    public DateienTests() => _factory.ReplaceServices = services =>
        services.AddKeyedSingleton<Func<string, long>>("dateien", (_, _) => _ => _free);

    public void Dispose() => _factory.Dispose();

    // Bewusst nachgebaut statt aus dem Modul referenziert: das prüft die Form der API.
    private sealed record CreateFile(string? Name, long Size);

    private sealed record FileDto(
        Guid Id, string Name, long Size, long Received, DateTime CreatedAt, DateTime ExpiresAt);

    private sealed record FileList(FileDto[] Items, long UsedBytes, long MaxUserBytes, long MaxFileBytes, int Days);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder => Path.Combine(_factory.DataDirectory, "dateien");

    [Fact]
    public async Task File_uploaded_in_parts_comes_back_unchanged()
    {
        var client = await Client();
        var content = Bytes(300_000);

        var file = await Create(client, "Übung (1).zip", content.Length);
        Assert.Empty((await List(client)).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Url}/{file.Id}/content", Ct)).StatusCode);
        for (var offset = 0; offset < content.Length; offset += 100_000)
            Assert.Equal(offset + 100_000, (await Append(client, file.Id, offset, content[offset..(offset + 100_000)])).Received);

        var listed = Assert.Single((await List(client)).Items);
        Assert.Equal((file.Id, "Übung (1).zip", 300_000), (listed.Id, listed.Name, listed.Size));
        var response = await client.GetAsync($"{Url}/{file.Id}/content", Ct);
        Assert.Equal(content, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("Übung (1).zip", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Interrupted_download_can_continue()
    {
        var client = await Client();
        var content = Bytes(1000);
        var file = await Upload(client, "a.bin", content);
        var whole = await client.GetAsync($"{Url}/{file.Id}/content", Ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Url}/{file.Id}/content");
        request.Headers.Range = new RangeHeaderValue(400, null);
        request.Headers.IfRange = new RangeConditionHeaderValue(whole.Headers.ETag!);
        var rest = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.PartialContent, rest.StatusCode);
        Assert.Equal(content[400..], await rest.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Interrupted_part_does_not_count_and_can_be_sent_again()
    {
        var client = await Client();
        var content = Bytes(200_000);
        var file = await Create(client, "a.bin", content.Length);
        await Append(client, file.Id, 0, content[..100_000]);

        await Assert.ThrowsAnyAsync<Exception>(() => client.PutAsync(
            $"{Url}/{file.Id}/content?offset=100000", new StreamContent(new BreakingStream(50_000)), Ct));

        Assert.Equal(100_000, (await Get(client, file.Id)).Received);
        // Der abgebrochene Teil gibt die Datei erst frei, wenn der Server den Abbruch bemerkt hat.
        HttpResponseMessage response;
        do
            response = await Put(client, file.Id, 100_000, content[100_000..]);
        while (response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(content, await client.GetByteArrayAsync($"{Url}/{file.Id}/content", Ct));
    }

    [Fact]
    public async Task Wrong_parts_are_rejected_and_change_nothing()
    {
        var client = await Client();
        var file = await Create(client, "a.bin", 10);
        await Append(client, file.Id, 0, Bytes(4));

        Assert.Equal(HttpStatusCode.Conflict, (await Put(client, file.Id, 0, Bytes(4))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Put(client, file.Id, 5, Bytes(5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(client, file.Id, 4, Bytes(7))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(client, file.Id, 4, [])).StatusCode);
        Assert.Equal(4, (await Get(client, file.Id)).Received);
        await Append(client, file.Id, 4, Bytes(6));
        Assert.Equal(HttpStatusCode.Conflict, (await Put(client, file.Id, 10, Bytes(1))).StatusCode);
    }

    [Fact]
    public async Task Part_over_25_MB_is_rejected_with_or_without_length()
    {
        var client = await Client();
        var file = await Create(client, "a.bin", 40_000_000);
        var tooLarge = new byte[25_000_001];

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Put(client, file.Id, 0, tooLarge)).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Url}/{file.Id}/content?offset=0")
        {
            Content = new ByteArrayContent(tooLarge),
        };
        request.Headers.TransferEncodingChunked = true;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(request, Ct)).StatusCode);
        Assert.Equal(25_000_000, (await Append(client, file.Id, 0, tooLarge[1..])).Received);
    }

    [Fact]
    public async Task Same_part_twice_at_once_counts_only_once()
    {
        var client = await Client();
        var content = Bytes(1_000_000);
        var file = await Create(client, "a.bin", content.Length);

        var codes = (await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Put(client, file.Id, 0, content))))
            .Select(response => response.StatusCode).ToList();

        Assert.Single(codes, HttpStatusCode.OK);
        Assert.Equal(7, codes.Count(code => code == HttpStatusCode.Conflict));
        Assert.Equal(content, await client.GetByteArrayAsync($"{Url}/{file.Id}/content", Ct));
    }

    [Fact]
    public async Task Empty_file_is_complete_at_once()
    {
        var client = await Client();

        var file = await Create(client, "leer.txt", 0);

        Assert.Equal(file, Assert.Single((await List(client)).Items));
        Assert.Empty(await client.GetByteArrayAsync($"{Url}/{file.Id}/content", Ct));
        Assert.Equal(_factory.Clock.GetUtcNow().UtcDateTime.AddDays(7), file.ExpiresAt);
    }

    [Fact]
    public async Task Only_the_file_name_of_a_path_counts()
    {
        var client = await Client();

        Assert.Equal("passwd", (await Create(client, "../../etc/passwd", 1)).Name);
        Assert.Equal("a.txt", (await Create(client, @"C:\Users\anna\a.txt", 1)).Name);
        foreach (var name in new[] { null, "", " ", "ordner/", "a\nb", new string('n', 256) })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync(Url, new CreateFile(name, 1), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync(Url, new CreateFile("a", -1), Ct)).StatusCode);
    }

    [Fact]
    public async Task Limits_per_file_and_user()
    {
        _factory.Settings["Dateien:MaxFileMegabytes"] = "10";
        _factory.Settings["Dateien:MaxUserMegabytes"] = "25";
        var client = await Client();

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await client.PostAsJsonAsync(Url, new CreateFile("a", 10 * Megabyte + 1), Ct)).StatusCode);
        // Gleichzeitig, damit zwei Anfragen nicht denselben Rest vergeben.
        var codes = (await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            client.PostAsJsonAsync(Url, new CreateFile("a", 10 * Megabyte), Ct)))).Select(r => r.StatusCode).ToList();

        Assert.Equal(2, codes.Count(code => code == HttpStatusCode.Created));
        Assert.Equal(4, codes.Count(code => code == HttpStatusCode.Conflict));
        var list = await List(client);
        Assert.Equal((20 * Megabyte, 25 * Megabyte, 10 * Megabyte, 7),
            (list.UsedBytes, list.MaxUserBytes, list.MaxFileBytes, list.Days));
        await Create(await Client("ben"), "a", 10 * Megabyte);
    }

    [Fact]
    public async Task Default_limit_is_one_gigabyte()
    {
        var client = await Client();

        await Create(client, "a", 1024 * Megabyte);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await client.PostAsJsonAsync(Url, new CreateFile("a", 1024 * Megabyte + 1), Ct)).StatusCode);
    }

    [Fact]
    public async Task Refuses_when_the_disk_would_get_full()
    {
        _free = 1_000_000_000 + 100;
        var client = await Client();

        await Create(client, "a", 60);
        // Die 60 sind versprochen, auch wenn noch nichts davon da ist.
        Assert.Equal(HttpStatusCode.InsufficientStorage,
            (await (await Client("ben")).PostAsJsonAsync(Url, new CreateFile("b", 41), Ct)).StatusCode);
        await Create(client, "c", 40);
    }

    [Fact]
    public async Task Foreign_file_returns_404()
    {
        var anna = await Client();
        var ben = await Client("ben");
        var file = await Upload(anna, "privat.txt", Bytes(5));
        var open = await Create(anna, "offen.txt", 5);

        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{Url}/{file.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{Url}/{file.Id}/content", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync($"{Url}/{file.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(ben, open.Id, 0, Bytes(5))).StatusCode);
        Assert.Empty((await List(ben)).Items);
        Assert.Equal(0, (await List(ben)).UsedBytes);
        Assert.Single((await List(anna)).Items);
    }

    [Fact]
    public async Task Deleting_removes_the_content_too()
    {
        var client = await Client();
        var file = await Upload(client, "a.bin", Bytes(5));
        Assert.Single(Directory.GetFiles(Folder));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Url}/{file.Id}", Ct)).StatusCode);

        Assert.Empty(Directory.GetFiles(Folder));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{Url}/{file.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Uploads_expire_after_a_day_and_files_after_seven()
    {
        var client = await Client();
        await Create(client, "angefangen", 5);
        var file = await Upload(client, "fertig", Bytes(5));
        Assert.Equal(_factory.Clock.GetUtcNow().UtcDateTime.AddDays(7), file.ExpiresAt);

        _factory.Clock.Advance(TimeSpan.FromHours(25));
        await RunCleanup();
        Assert.Single(Directory.GetFiles(Folder));
        Assert.Equal(5, (await List(client)).UsedBytes);

        _factory.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Url}/{file.Id}/content", Ct)).StatusCode);
        await RunCleanup();
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Cleanup_leaves_foreign_and_fresh_files_alone()
    {
        var client = await Client();
        await List(client);
        var orphan = Path.Combine(Folder, $"{Guid.NewGuid():n}.datei");
        var fresh = Path.Combine(Folder, $"{Guid.NewGuid():n}.datei");
        string[] foreign = [Path.Combine(Folder, "urlaub.datei"), Path.Combine(Folder, "notiz.txt")];
        foreach (var path in (string[])[orphan, fresh, .. foreign])
        {
            await File.WriteAllTextAsync(path, "x", Ct);
            if (path != fresh)
                File.SetLastWriteTimeUtc(path, _factory.Clock.GetUtcNow().UtcDateTime.AddHours(-2));
        }

        await RunCleanup();

        Assert.Equal([fresh, .. foreign], Directory.GetFiles(Folder).OrderByDescending(p => p == fresh)
            .ThenByDescending(p => p.EndsWith(".datei", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Dateien:Days", "0")]
    [InlineData("Dateien:MaxFileMegabytes", "viel")]
    [InlineData("Dateien:Directory", "/dev/null/geht-nicht")]
    public async Task Bad_setting_disables_only_this_module(string name, string value)
    {
        _factory.Settings[name] = value;

        var modules = await (await _factory.CreateSessionClient("anna"))
            .GetFromJsonAsync<JsonElement[]>("/api/modules", Ct);

        var module = modules!.Single(m => m.GetProperty("id").GetString() == "dateien");
        Assert.False(module.GetProperty("active").GetBoolean());
        Assert.Contains(value, module.GetProperty("error").GetString());
        Assert.True(modules!.Single(m => m.GetProperty("id").GetString() == "good").GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Own_folder_can_be_set()
    {
        var folder = Path.Combine(_factory.DataDirectory, "grosse-platte");
        _factory.Settings["Dateien:Directory"] = folder;

        await Upload(await Client(), "a", Bytes(5));

        Assert.Single(Directory.GetFiles(folder));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task Agent_lists_and_deletes_own_files_only()
    {
        await using var anna = await _factory.CreateMcpClient("anna", "dateien", write: true);
        await using var ben = await _factory.CreateMcpClient("ben", "dateien", write: true);
        var client = await Client();
        var file = await Upload(client, "a.bin", Bytes(5));
        var id = new Dictionary<string, object?> { ["id"] = file.Id };

        Assert.Equal([file], Read(await Call(anna, "dateien_list")).Items);
        Assert.Empty(Read(await Call(ben, "dateien_list")).Items);
        Assert.True((await Call(ben, "dateien_delete", id)).IsError);
        Assert.Single((await List(client)).Items);
        await Call(anna, "dateien_delete", id);
        Assert.Empty((await List(client)).Items);
    }

    [Fact]
    public async Task Read_only_agent_cannot_delete()
    {
        await using var agent = await _factory.CreateMcpClient("anna", "dateien", write: false);
        var file = await Upload(await Client(), "a.bin", Bytes(5));

        Assert.Equal(["dateien_list"], (await agent.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name));
        await Assert.ThrowsAnyAsync<McpException>(
            () => Call(agent, "dateien_delete", new() { ["id"] = file.Id }));
        Assert.Single((await List(await Client())).Items);
    }

    [Fact]
    public async Task Requires_a_token_for_this_module()
    {
        var other = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().GetAsync(Url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Url, Ct)).StatusCode);
    }

    private Task<HttpClient> Client(string name = "anna") => _factory.CreateTokenClient(name, "dateien");

    private Task RunCleanup()
        => _factory.Services.GetServices<IHostedService>().OfType<CleanupService>().Single().RunOnceAsync(Ct);

    private static byte[] Bytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    private static async Task<FileDto> Create(HttpClient client, string name, long size)
    {
        var response = await client.PostAsJsonAsync(Url, new CreateFile(name, size), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FileDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> Put(HttpClient client, Guid id, long offset, byte[] part)
        => client.PutAsync($"{Url}/{id}/content?offset={offset}", new ByteArrayContent(part), Ct);

    private static async Task<FileDto> Append(HttpClient client, Guid id, long offset, byte[] part)
    {
        var response = await Put(client, id, offset, part);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FileDto>(Ct))!;
    }

    private static async Task<FileDto> Upload(HttpClient client, string name, byte[] content)
        => await Append(client, (await Create(client, name, content.Length)).Id, 0, content);

    private static async Task<FileDto> Get(HttpClient client, Guid id)
        => (await client.GetFromJsonAsync<FileDto>($"{Url}/{id}", Ct))!;

    private static async Task<FileList> List(HttpClient client)
        => (await client.GetFromJsonAsync<FileList>(Url, Ct))!;

    private static async Task<CallToolResult> Call(
        McpClient agent, string tool, Dictionary<string, object?>? arguments = null)
        => await agent.CallToolAsync(tool, arguments, cancellationToken: Ct);

    private static FileList Read(CallToolResult result)
        => JsonSerializer.Deserialize<FileList>(
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, JsonSerializerOptions.Web)!;

    /// <summary>Bricht nach so vielen Bytes ab wie eine getrennte Verbindung.</summary>
    private sealed class BreakingStream(int length) : MemoryStream(new byte[length])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => await base.ReadAsync(buffer, cancellationToken) is > 0 and var read
                ? read
                : throw new IOException("Verbindung getrennt");
    }
}
