using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>Was der Kern von sich aus bei Modulen im eigenen Prozess aufruft.</summary>
public sealed class ModuleCalls(ModuleProcesses processes, ModuleRoles roles, TimeProvider time, ILogger<ModuleCalls> logger)
{
    private const int MaxResultBytes = 10_000_000;
    private const int MaxProblemBytes = 100_000;

    private static readonly TimeSpan ToolWithin = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CleanupWithin = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Was das Modul über sich sagt. Der Kern hebt es neben dem Paket auf, deshalb weckt er das Modul dafür nur einmal.
    /// </summary>
    /// <exception cref="ModuleStartException">Das Modul startet nicht.</exception>
    public async Task<ModuleInfo> InfoAsync(InstalledModule module, CancellationToken ct)
    {
        if (await KnownInfoAsync(module, ct) is { } known)
            return known;

        ModuleLease lease;
        try
        {
            lease = await processes.AcquireAsync(module.Id, ct);
        }
        catch (RejectedException ex)
        {
            throw new ModuleStartException(processes.ErrorOf(module.Id) ?? Text.From(ex), ex);
        }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + ModuleProtocol.InfoPath);
            using var response = await SendAsync(module, lease, request, ToolWithin, ModuleProcesses.MaxInfoBytes, ct);
            var info = await response.Content.ReadFromJsonAsync<ModuleInfo>(Json, ct);
            if (!Fits(info, module))
                throw new ModuleStartException(T($"The answer to {ModuleProtocol.InfoPath} is invalid."));
            var api = await ApiDescription.FetchAsync(lease.Http, module, time, logger, ct);
            await WriteDescriptionAsync(module, info!, api, ct);
            return info!;
        }
        finally
        {
            await processes.SleepAgainAsync(lease);
        }
    }

    /// <returns>null, wenn das Werkzeug nichts zurückgibt.</returns>
    /// <exception cref="RejectedException">Mit dem Text für den Agenten.</exception>
    public async Task<JsonElement?> ToolAsync(
        InstalledModule module, string tool, JsonElement arguments, ClaimsPrincipal agent, CancellationToken ct)
    {
        using var lease = await processes.AcquireAsync(module.Id, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost" + ModuleProtocol.ToolsPath + tool);
        request.Content = JsonContent.Create(arguments);
        request.Headers.AcceptLanguage.ParseAdd(CultureInfo.CurrentUICulture.Code());
        request.AddCaller(agent, ModuleProtocol.CallerAgent, await roles.HeaderAsync(agent, lease.Module, ct));
        using var response = await SendAsync(module, lease, request, ToolWithin, MaxResultBytes, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return result.ValueKind == JsonValueKind.Null ? null : result;
    }

    /// <summary>Lässt das Modul aufräumen. Musste der Kern es dafür wecken, schläft es danach gleich wieder.</summary>
    public async Task CleanupAsync(InstalledModule module, CancellationToken ct)
    {
        var lease = await processes.AcquireAsync(module.Id, ct);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost" + ModuleProtocol.CleanupPath);
            using var response = await SendAsync(module, lease, request, CleanupWithin, MaxProblemBytes, ct);
        }
        finally
        {
            await processes.SleepAgainAsync(lease);
        }
    }

    /// <returns>Eine erfolgreiche Antwort, ganz im Speicher.</returns>
    private async Task<HttpResponseMessage> SendAsync(
        InstalledModule module, ModuleLease lease, HttpRequestMessage request, TimeSpan within, long maxBytes, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(within, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, lease.Ending, ct);
        HttpResponseMessage? response = null;
        try
        {
            response = await lease.Http.SendAsync(request, either.Token);
            await response.Content.LoadIntoBufferAsync(maxBytes, either.Token);
        }
        catch (Exception ex)
        {
            response?.Dispose();
            if (ct.IsCancellationRequested)
                throw;
            if (lease.Refusal is { } refusal)
                throw refusal;
            if (ex is OperationCanceledException)
                throw ModuleErrors.TooSlow(module);
            if (ex is HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded })
                throw new RejectedException(T($"The result is too large, {maxBytes / 1_000_000} MB are allowed."));
            logger.LogWarning(ex, "Module {ModuleId} aborted the request", module.Id);
            await lease.WaitForEndAsync(ct);
            throw ModuleErrors.Crashed(module);
        }

        if (response.IsSuccessStatusCode)
            return response;
        using (response)
            throw await ReadDetailAsync(response, ct) is { Length: > 0 } detail
                ? new RejectedException(detail, (int)response.StatusCode)
                : new InvalidOperationException(
                    $"Module \"{module.Id}\" answers {request.RequestUri!.AbsolutePath} with {(int)response.StatusCode}.");
    }

    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            return null;
        try
        {
            return (await response.Content.ReadFromJsonAsync<Problem>(Json, ct))?.Detail;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <returns>Was der Kern vom Modul schon weiß, ohne es zu wecken; null, wenn es neu ist.</returns>
    public async Task<ModuleInfo?> KnownInfoAsync(InstalledModule module, CancellationToken ct)
    {
        try
        {
            await using var file = File.OpenRead(module.DescriptionFile);
            var info = await JsonSerializer.DeserializeAsync<ModuleInfo>(file, Json, ct);
            return Fits(info, module) ? info : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "The description of module {ModuleId} is not readable and will be fetched again", module.Id);
            return null;
        }
    }

    /// <summary>Hebt auf, was das Modul über sich sagt.</summary>
    /// <param name="api">Schon geprüft, siehe <see cref="ApiDescription"/>.</param>
    public static async Task WriteDescriptionAsync(InstalledModule module, ModuleInfo info, byte[]? api, CancellationToken ct)
    {
        // Zuerst: Nach einem Absturz dazwischen fehlt die andere noch, und der Kern fragt nach beidem noch einmal.
        if (api is null)
            File.Delete(module.ApiFile);
        else
            await WriteAsync(module.ApiFile, api, ct);
        await WriteAsync(module.DescriptionFile, JsonSerializer.SerializeToUtf8Bytes(info, Json), ct);
    }

    private static async Task WriteAsync(string file, byte[] content, CancellationToken ct)
    {
        // Erst daneben, damit nach einem Absturz keine halbe Datei gilt.
        var temporary = file + ".tmp";
        await File.WriteAllBytesAsync(temporary, content, ct);
        File.Move(temporary, file, overwrite: true);
    }

    // Beim Lesen von JSON bleiben fehlende Felder null, trotz der Typen.
    private static bool Fits(ModuleInfo? info, InstalledModule module)
        => info is { Tools: not null } && info.Id == module.Id && info.Version == module.Manifest!.Version.ToString();

    private sealed record Problem(string? Detail);
}
