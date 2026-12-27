using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Share;

/// <summary>Steht an jedem öffentlichen Weg eines Moduls im eigenen Prozess.</summary>
public sealed record PublicModuleRoute(string ModuleId, PublicRoute Way);

/// <summary>
/// Reicht Anfragen von Besuchern ohne Anmeldung an ein Modul im eigenen Prozess durch, nur auf Wegen aus module.json. Das Modul
/// bekommt eine neue Anfrage und nie die des Besuchers. Liegt es am Modul, setzt er nur den Status: Die Seite dazu schreibt
/// <see cref="PublicSite"/>, ohne ein Wort über das Modul.
/// </summary>
public sealed class PublicForwarder(
    ModuleProcesses processes, ModuleForwarder forwarder, ModuleCatalog catalog, TimeProvider time, ILogger<PublicForwarder> logger)
{
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(30);

    /// <summary>Nur das kommt vom Besucher beim Modul an.</summary>
    private static readonly string[] PassedHeaders =
        ["Accept", "Accept-Language", "If-None-Match", "If-Modified-Since", "Range", "User-Agent"];

    /// <summary>Die Endpunkte zu den Wegen eines Moduls. Welche Version antwortet, steht erst bei der Anfrage fest.</summary>
    internal static IReadOnlyList<RouteEndpoint> Build(IServiceProvider services, string moduleId, IReadOnlyList<PublicRoute> ways)
    {
        var routes = new ModuleRoutes(services);
        foreach (var way in ways)
            routes.MapMethods(way.Path, [way.Method], http => http.RequestServices.GetRequiredService<PublicForwarder>().ForwardAsync(http, moduleId, way))
                .WithMetadata(new PublicModuleRoute(moduleId, way))
                // Die Endpunkte aller Routentabellen stehen in einer Liste, aus der auch /docs entsteht.
                .ExcludeFromDescription();
        return [.. routes.DataSources.SelectMany(source => source.Endpoints).Cast<RouteEndpoint>()];
    }

    /// <summary>
    /// Ob es den Weg gerade gibt. Geprüft, bevor jemand den Body liest: Sonst verriete schon dessen Grenze, dass hier etwas ist.
    /// </summary>
    public async Task<bool> ExistsAsync(HttpContext http, PublicModuleRoute route)
        => IsPlain(http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget)
            && catalog.Find(route.ModuleId) is { IsActive: true, Installed: not null }
            && !(await http.RequestServices.GetRequiredService<ModuleStates>().DisabledAsync(http.RequestAborted)).Contains(route.ModuleId);

    /// <summary>
    /// Nur Adressen, die jeder gleich liest. Kestrel löst "%2e%2e" vor dem Routing auf, das Modul bekommt aber die rohe Adresse:
    /// Bliebe hier etwas zum Auflösen, träfe es dort eine andere Route als die geprüfte.
    /// </summary>
    internal static bool IsPlain(string target)
    {
        var path = PathOf(target);
        return path.StartsWith('/')
            && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '~' or '-' or '/')
            && path[1..].Split('/').All(part => part is not ("" or "." or ".."));
    }

    private static string PathOf(string target) => target.Split('?', 2)[0];

    private async Task ForwardAsync(HttpContext http, string moduleId, PublicRoute way)
    {
        // Ohne Body fehlt er, siehe PublicSite.
        var body = http.Features.Get<PublicBody>();
        ModuleLease lease;
        try
        {
            lease = await processes.AcquireAsync(moduleId, http.RequestAborted);
        }
        catch (RejectedException ex)
        {
            Refuse(http, ex);
            return;
        }
        using (lease)
        {
            // Wer auf ein Update gewartet hat, kam über einen Weg der alten Version. Die neue hat ihn vielleicht nicht mehr.
            if (lease.Module.Manifest!.Public.Any(known => known.Method == way.Method && known.Shape == way.Shape
                && (body?.Length ?? 0) <= known.MaxBytes))
                await ForwardAsync(http, lease, body);
            else
                http.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    }

    private async Task ForwardAsync(HttpContext http, ModuleLease lease, PublicBody? body)
    {
        using var limit = new CancellationTokenSource(AnswerWithin, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, lease.Ending, http.RequestAborted);
        // Erst jetzt, denn das Warten auf das Modul kann dauern, und eine Sperre gilt sofort.
        using var request = CreateRequest(http, body, await BlockedAsync(http));

        HttpResponseMessage response;
        try
        {
            response = await SendAsync(lease, request, either.Token);
        }
        catch (Exception) when (http.RequestAborted.IsCancellationRequested)
        {
            return;
        }
        catch (Exception) when (lease.Refusal is not null)
        {
            Refuse(http, lease.Refusal!);
            return;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Module {ModuleId} did not answer a visitor in time", lease.Module.Id);
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Module {ModuleId} aborted the request of a visitor", lease.Module.Id);
            await lease.WaitForEndAsync(http.RequestAborted);
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using (response)
            // Der Inhalt dazu verriete, dass es hier ein Modul gibt.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                http.Response.StatusCode = StatusCodes.Status404NotFound;
            else
                await forwarder.AnswerAsync(http, lease.Module, lease, response, heavy: false, limit, either.Token);
    }

    private static async Task<HttpResponseMessage> SendAsync(ModuleLease lease, HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await lease.Http.SendAsync(request, ct);
        }
        catch
        {
            // Hier wird nichts mehr daraus, und bis der Besucher seine Antwort hat, kann es dauern.
            request.Content?.Dispose();
            throw;
        }
    }

    private static HttpRequestMessage CreateRequest(HttpContext http, PublicBody? body, string blocked)
    {
        var request = new HttpRequestMessage(
            new HttpMethod(http.Request.Method),
            new Uri(
                "http://localhost" + ModuleProtocol.PublicPath + http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget,
                new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        foreach (var name in PassedHeaders)
            if (http.Request.Headers.TryGetValue(name, out var values))
                request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
        request.Headers.Add(ModuleProtocol.Caller, ModuleProtocol.CallerPublic);
        request.Headers.Add(ModuleProtocol.BlockedUsers, blocked);
        if (HttpMethods.IsPost(http.Request.Method))
        {
            request.Content = body?.HandOver() ?? new ByteArrayContent([]);
            if (http.Request.ContentType is { } type)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        }
        else
        {
            body?.Dispose();
        }
        return request;
    }

    private static async Task<string> BlockedAsync(HttpContext http)
        => string.Join(',', await http.RequestServices.GetRequiredService<CoreDbContext>().Users
            .Where(user => user.Disabled).Select(user => user.Id).ToListAsync(http.RequestAborted));

    private static void Refuse(HttpContext http, RejectedException reason)
        => http.Response.StatusCode = reason.Status == StatusCodes.Status404NotFound
            ? StatusCodes.Status404NotFound : StatusCodes.Status503ServiceUnavailable;
}
