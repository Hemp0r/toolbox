using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using static Toolbox.Client.ToolboxJsonContext;

namespace Toolbox.Client;

/// <summary>
/// Die HTTP-API der Toolbox. Adresse, Anmeldung und Zeitlimit bringt der <see cref="HttpClient"/> mit.
/// Jeder Fehler ist eine <see cref="ToolboxException"/>, nur ein Abbruch durch den Aufrufer nicht.
/// </summary>
public sealed class ToolboxClient(HttpClient http)
{
    private const string Modules = "/api/modules";
    private const string Snippets = "/api/snippets";
    private const string Files = "/api/dateien";
    private const string Tokens = "/api/tokens";
    private const string Connect = "/api/connect";
    private const string PlainText = "text/plain";
    private const string Json = "application/json";
    private const string ProblemJson = "application/problem+json";

    // Ohne die Prüfung würde aus einem halben Emoji still ein anderes Zeichen.
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public Task<Me> GetMeAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, "/api/me", null, Default.Me, ct);

    public Task<IReadOnlyList<ModuleInfo>> GetModulesAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, Modules, null, Default.IReadOnlyListModuleInfo, ct);

    /// <summary>Die Webseite eines Moduls, mit neuem Ticket. Geht nur mit Browser-Sitzung.</summary>
    public Task<ModulePage> GetModulePageAsync(string id, CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Modules}/{Uri.EscapeDataString(id)}/page", null, Default.ModulePage, ct);

    /// <summary>Alle Module mit ihren Regeln. Geht nur mit Browser-Sitzung, für Admins und in der Einrichtung.</summary>
    public Task<ModuleOverview> GetModuleOverviewAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Modules}/admin", null, Default.ModuleOverview, ct);

    /// <summary>Ersetzt die Regeln eines Moduls ganz. Nur für Admins.</summary>
    public Task SetModuleRulesAsync(string id, ModuleRules rules, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Put, $"{Modules}/{Uri.EscapeDataString(id)}/access",
            JsonBody(rules, Default.ModuleRules), ct);

    /// <summary>Macht den Nutzer zum Admin und speichert die Regeln. Geht nur einmal.</summary>
    /// <param name="modules">Regeln je Modul-ID; was fehlt, bleibt, wie es ist.</param>
    public Task CompleteSetupAsync(IReadOnlyDictionary<string, ModuleRules> modules, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/setup",
            JsonBody(new CompleteSetupRequest(modules), Default.CompleteSetupRequest), ct);

    /// <summary>Meldet ein Paket an. Ein anderes, das gerade hochgeladen wird, verfällt dabei.</summary>
    public Task<CreatedPackageUpload> CreatePackageUploadAsync(long size, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, $"{Modules}/uploads",
            JsonBody(new CreatePackageUploadRequest(size), Default.CreatePackageUploadRequest), Default.CreatedPackageUpload, ct);

    /// <summary>Hängt höchstens 20 MB an.</summary>
    /// <returns>Wo es weitergeht. Das muss nicht hinter diesem Teil sein: Vielleicht war er schon da.</returns>
    public async Task<long> UploadPackagePartAsync(Guid id, long offset, ReadOnlyMemory<byte> part, CancellationToken ct)
    {
        using var response = await SendAsync(
            HttpMethod.Put, $"{Modules}/uploads/{id}?offset={offset}", new ReadOnlyMemoryContent(part), ct);
        if (response.StatusCode == HttpStatusCode.Conflict
            && Parse(await response.Content.ReadAsByteArrayAsync(ct), Default.WrongOffset) is { } wrong)
            return wrong.Offset;
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge && MediaType(response) != ProblemJson)
            throw new ToolboxException(
                ToolboxError.Rejected, T($"The reverse proxy does not let parts of 20 MB through (client_max_body_size)."));
        await EnsureAsync(response, response.StatusCode == HttpStatusCode.NoContent, ct);
        return offset + part.Length;
    }

    /// <summary>Prüft das hochgeladene Paket. Eingespielt wird es dabei noch nicht.</summary>
    public Task<PackagePreview> CheckPackageAsync(Guid id, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, $"{Modules}/uploads/{id}/check", null, Default.PackagePreview, ct);

    public Task DeletePackageUploadAsync(Guid id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Modules}/uploads/{id}", ct);

    /// <summary>Fragt jetzt alle Quellen. Was dabei scheiterte, steht in <see cref="ModuleOverview.Catalog"/>.</summary>
    public Task RefreshCatalogAsync(CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/catalog/refresh", ct);

    /// <summary>Trägt ein fremdes Repository ein. Das klappt nur, wenn der Server dort eine toolbox.json lesen konnte.</summary>
    public Task<SourceView> AddSourceAsync(string address, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, $"{Modules}/catalog/sources", JsonBody(new SourceRequest(address), Default.SourceRequest), Default.SourceView, ct);

    /// <summary>Module von dort laufen weiter, bekommen aber keine Updates mehr.</summary>
    public Task RemoveSourceAsync(string address, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/catalog/sources/remove", JsonBody(new SourceRequest(address), Default.SourceRequest), ct);

    /// <summary>
    /// Beginnt, ein Paket aus einer Quelle auf den Server zu laden. Wie es steht, sagt <see cref="CatalogView.Load"/>.
    /// Eingespielt wird es dabei noch nicht.
    /// </summary>
    /// <param name="address">null: aus dem Katalog der Toolbox.</param>
    public Task LoadCatalogPackageAsync(string id, string version, string? address, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/catalog/load",
            JsonBody(new LoadCatalogPackageRequest(id, version, address), Default.LoadCatalogPackageRequest), ct);

    /// <summary>Bricht das Laden ab oder verwirft das geladene Paket.</summary>
    /// <inheritdoc cref="LoadCatalogPackageAsync"/>
    public Task DropCatalogPackageAsync(string id, string version, string? address, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Modules}/catalog/load?id={Uri.EscapeDataString(id)}&version={Uri.EscapeDataString(version)}"
            + (address is null ? null : $"&address={Uri.EscapeDataString(address)}"), ct);

    /// <summary>Beginnt das Installieren. Wie es steht, sagt <see cref="ModuleOverview.Job"/>.</summary>
    /// <param name="package">Die Vorschau, die der Admin bestätigt hat.</param>
    public Task InstallModuleAsync(PackagePreview package, ModuleRules rules, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/{Uri.EscapeDataString(package.Id)}/install",
            JsonBody(new InstallModuleRequest(package.Content, rules, package.Address, package.TakesOver), Default.InstallModuleRequest), ct);

    /// <inheritdoc cref="InstallModuleAsync"/>
    public Task UpdateModuleAsync(PackagePreview package, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/{Uri.EscapeDataString(package.Id)}/update",
            JsonBody(new UpdateModuleRequest(package.Content, package.Address), Default.UpdateModuleRequest), ct);

    /// <summary>Beginnt den Wechsel zur vorigen Version.</summary>
    public Task GoBackAsync(string id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/{Uri.EscapeDataString(id)}/back", ct);

    /// <summary>Beginnt das Entfernen.</summary>
    /// <param name="deleteData">Auch Daten, Sicherungen und Rechte. Das lässt sich nicht zurücknehmen.</param>
    public Task RemoveModuleAsync(string id, bool deleteData, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Post, $"{Modules}/{Uri.EscapeDataString(id)}/remove",
            JsonBody(new RemoveModuleRequest(deleteData), Default.RemoveModuleRequest), ct);

    /// <summary>Löscht, was von einem entfernten Modul noch da ist.</summary>
    public Task DeleteModuleDataAsync(string id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Modules}/{Uri.EscapeDataString(id)}/data", ct);

    /// <summary>Die letzten Zeilen, die ein Modul ausgegeben hat.</summary>
    public Task<IReadOnlyList<string>> GetModuleOutputAsync(string id, CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Modules}/{Uri.EscapeDataString(id)}/output", null, Default.IReadOnlyListString, ct);

    /// <param name="page">Die erste Seite ist 1.</param>
    public Task<SnippetPage> ListSnippetsAsync(int page, int pageSize, CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Snippets}?page={page}&pageSize={pageSize}", null, Default.SnippetPage, ct);

    public Task<Snippet> CreateSnippetAsync(string content, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(content);
        }
        catch (EncoderFallbackException)
        {
            return Task.FromException<Snippet>(new ToolboxException(
                ToolboxError.Rejected, T($"The text contains invalid characters, for example half an emoji.")));
        }

        return ReadAsync(HttpMethod.Post, Snippets, Body(bytes, PlainText), Default.Snippet, ct);
    }

    /// <summary>Der ganze Inhalt, nicht nur die Vorschau.</summary>
    public async Task<string> GetContentAsync(Guid id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{Snippets}/{id}/raw", null, ct);
        return await TextAsync(response, ct);
    }

    /// <returns>
    /// null, wenn es keines gibt. Auch null, wenn das Modul "snippets" nicht läuft, denn die API antwortet
    /// dann genauso; Klarheit gibt <see cref="GetModulesAsync"/>.
    /// </returns>
    public async Task<string?> GetLatestContentAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{Snippets}/latest/raw", null, ct);
        // Nur die Toolbox antwortet so; unter einer falschen Adresse kommt eine Webseite.
        return response.StatusCode == HttpStatusCode.NotFound && MediaType(response) == ProblemJson
            ? null
            : await TextAsync(response, ct);
    }

    /// <param name="title">null lässt ihn unverändert, ein leerer Text entfernt ihn.</param>
    /// <param name="pinned">null lässt es unverändert.</param>
    public Task<Snippet> UpdateSnippetAsync(Guid id, string? title, bool? pinned, CancellationToken ct)
        => ReadAsync(HttpMethod.Patch, $"{Snippets}/{id}",
            JsonBody(new UpdateSnippetRequest(title, pinned), Default.UpdateSnippetRequest), Default.Snippet, ct);

    public Task DeleteSnippetAsync(Guid id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Snippets}/{id}", ct);

    public Task<StoredFiles> ListFilesAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, Files, null, Default.StoredFiles, ct);

    /// <summary>Meldet eine Datei an. Den Inhalt nimmt danach <c>PUT …/content?offset=</c> in Teilen entgegen.</summary>
    public Task<StoredFile> CreateFileAsync(string name, long size, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, Files,
            JsonBody(new CreateFileRequest(name, size), Default.CreateFileRequest), Default.StoredFile, ct);

    /// <summary>Auch für angefangene Uploads.</summary>
    public Task<StoredFile> GetFileAsync(Guid id, CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Files}/{id}", null, Default.StoredFile, ct);

    public Task DeleteFileAsync(Guid id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Files}/{id}", ct);

    /// <summary>Geht wie alles zu Tokens nur mit Browser-Sitzung.</summary>
    public Task<IReadOnlyList<TokenInfo>> ListTokensAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, Tokens, null, Default.IReadOnlyListTokenInfo, ct);

    public Task<CreatedToken> CreateTokenAsync(
        string name, string[] modules, int expiresInDays, TokenAccess access, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, Tokens,
            JsonBody(new CreateTokenRequest(name, modules, expiresInDays, access), Default.CreateTokenRequest),
            Default.CreatedToken, ct);

    /// <summary>Ob und an welchem Port sich KI-Agenten verbinden können.</summary>
    public Task<McpInfo> GetMcpInfoAsync(CancellationToken ct)
        => ReadAsync(HttpMethod.Get, $"{Tokens}/agents", null, Default.McpInfo, ct);

    public Task RevokeTokenAsync(Guid id, CancellationToken ct)
        => ExecuteAsync(HttpMethod.Delete, $"{Tokens}/{id}", ct);

    /// <summary>Erlaubt einer Desktop-App das Verbinden. Geht nur mit Browser-Sitzung.</summary>
    /// <param name="challenge">Der SHA-256 des Verifiers, den nur die App kennt (PKCE, S256).</param>
    /// <param name="name">Der Name des Rechners.</param>
    public Task<ConnectCode> CreateConnectCodeAsync(string challenge, string name, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, Connect,
            JsonBody(new ConnectRequest(challenge, name), Default.ConnectRequest), Default.ConnectCode, ct);

    /// <summary>Tauscht den Code gegen ein Token. Geht ohne Anmeldung, aber je Code nur einmal.</summary>
    public Task<CreatedToken> RedeemConnectCodeAsync(string code, string verifier, CancellationToken ct)
        => ReadAsync(HttpMethod.Post, $"{Connect}/token",
            JsonBody(new RedeemCodeRequest(code, verifier), Default.RedeemCodeRequest), Default.CreatedToken, ct);

    /// <summary>Beendet alle Sitzungen des Nutzers; Tokens bleiben gültig.</summary>
    public Task LogoutAsync(CancellationToken ct) => ExecuteAsync(HttpMethod.Post, "/logout", ct);

    private async Task<T> ReadAsync<T>(
        HttpMethod method, string path, HttpContent? body, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        using var response = await SendAsync(method, path, body, ct);
        await EnsureAsync(response, response.IsSuccessStatusCode && MediaType(response) == Json, ct);
        return Parse(await response.Content.ReadAsByteArrayAsync(ct), type) ?? throw Unexpected(response);
    }

    private Task ExecuteAsync(HttpMethod method, string path, CancellationToken ct)
        => ExecuteAsync(method, path, null, ct);

    private async Task ExecuteAsync(HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, ct);
        await EnsureAsync(response, response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted, ct);
    }

    private static async Task<string> TextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await EnsureAsync(response, response.IsSuccessStatusCode && MediaType(response) == PlainText, ct);
        // Selbst dekodieren: ReadAsStringAsync würde ein BOM entfernen.
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct));
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body };
        try
        {
            // Liest auch den Body schon ein, deshalb gelten Zeitlimit und Fehlerbehandlung hier für alles.
            return await http.SendAsync(request, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ToolboxException(
                ToolboxError.Unreachable, T($"Toolbox does not answer in time."), ex);
        }
        catch (HttpRequestException ex)
        {
            ct.ThrowIfCancellationRequested();
            throw new ToolboxException(
                ToolboxError.Unreachable, T($"Toolbox cannot be reached."), ex);
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, bool expected, CancellationToken ct)
    {
        if (expected)
            return;

        var (error, fallback) = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => (ToolboxError.NotSignedIn, T($"The sign-in is missing or has expired.")),
            HttpStatusCode.Forbidden => (ToolboxError.Forbidden, T($"You do not have permission for this.")),
            HttpStatusCode.NotFound => (ToolboxError.NotFound, T($"This does not exist, or no longer exists.")),
            HttpStatusCode.RequestEntityTooLarge => (ToolboxError.Rejected, T($"The text is too large.")),
            HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.UnsupportedMediaType
                or HttpStatusCode.InsufficientStorage
                => (ToolboxError.Rejected, T($"Toolbox rejected the input.")),
            HttpStatusCode.TooManyRequests
                => (ToolboxError.TooManyRequests, T($"Too many attempts. Please wait a minute.")),
            // So antwortet ein Proxy, solange die Toolbox dahinter nicht läuft.
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                => (ToolboxError.Unreachable, T($"Toolbox cannot be reached right now.")),
            _ => throw Unexpected(response),
        };
        throw new ToolboxException(error, await ProblemTextAsync(response, ct) ?? fallback);
    }

    /// <returns>Der Text der API; null, wenn sie keinen mitschickt.</returns>
    private static async Task<string?> ProblemTextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (MediaType(response) != ProblemJson
            || Parse(await response.Content.ReadAsByteArrayAsync(ct), Default.Problem) is not { } problem)
            return null;

        var text = problem.Errors is { Count: > 0 } errors
            ? string.Join(' ', errors.Values.SelectMany(messages => messages))
            : problem.Detail;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    // Ohne den Inhalt der Antwort, denn der kann alles Mögliche sein.
    private static ToolboxException Unexpected(HttpResponseMessage response) => new(
        ToolboxError.Unexpected,
        (int)response.StatusCode is >= 300 and < 400
            ? T($"A redirect answers instead of Toolbox. Is the address correct?")
            : T($"Unexpected answer (status {(int)response.StatusCode}). Is the Toolbox address correct?"));

    /// <returns>null, wenn es kein passendes JSON ist.</returns>
    private static T? Parse<T>(byte[] json, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? MediaType(HttpResponseMessage response)
        => response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();

    private static ByteArrayContent JsonBody<T>(T value, JsonTypeInfo<T> type)
        => Body(JsonSerializer.SerializeToUtf8Bytes(value, type), Json);

    private static ByteArrayContent Body(byte[] bytes, string mediaType) => new(bytes)
    {
        Headers = { ContentType = new MediaTypeHeaderValue(mediaType, "utf-8") },
    };
}
