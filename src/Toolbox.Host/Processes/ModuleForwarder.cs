using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>
/// Reicht Anfragen an ein Modul im eigenen Prozess durch. Anmeldung und Zugriff sind vorher geprüft; hier geht es darum,
/// dass weder der Nutzer das Modul noch das Modul den Browser des Nutzers über den Kern täuschen kann.
/// </summary>
public sealed class ModuleForwarder(ModuleProcesses processes, TimeProvider time, ILogger<ModuleForwarder> logger)
{
    // Cloudflare wartet nur 100 Sekunden auf den Anfang der Antwort.
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(90);

    // Danach fragt der Browser neu an und zeigt dabei, dass er noch darf.
    private static readonly TimeSpan MaxStream = TimeSpan.FromMinutes(10);

    /// <summary>Gelten nur für die einzelne Verbindung.</summary>
    private static readonly HashSet<string> ConnectionHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Expect", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "Proxy-Connection", "TE", "Trailer",
        "Transfer-Encoding", "Upgrade",
    };

    /// <summary>Betreffen die Anmeldung an der Toolbox oder nur den Kern.</summary>
    private static readonly HashSet<string> PrivateHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Host",
    };

    /// <summary>Wirken auf die ganze Adresse der Toolbox oder täuschen eine Anmeldung vor.</summary>
    private static readonly HashSet<string> ForbiddenAnswers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Alt-Svc", "Clear-Site-Data", "Service-Worker-Allowed", "Set-Cookie", "Strict-Transport-Security", "WWW-Authenticate",
    };

    public async Task ForwardAsync(HttpContext http, InstalledModule module)
    {
        // Unverändert, nie aus Request.Path neu gebaut: Aus "%252e%252e" würde dabei "%2e%2e", das Modul läse es als ".."
        // und ein Nutzer käme mit dem Geheimnis des Kerns an "/_toolbox/…".
        var target = http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget;
        if (!target.StartsWith('/'))
        {
            await ProblemAsync(http, StatusCodes.Status400BadRequest, "Diese Form der Adresse geht hier nicht.");
            return;
        }
        if (http.Request.ContentLength > ModuleProtocol.MaxBodyBytes)
        {
            await TooLargeAsync(http);
            return;
        }

        ModuleLease lease;
        try
        {
            lease = await processes.AcquireAsync(module, http.RequestAborted);
        }
        catch (RejectedException ex)
        {
            http.Response.Headers.RetryAfter = "5";
            await ProblemAsync(http, ex.Status, ex.Message);
            return;
        }
        using (lease)
            await ForwardAsync(http, module, lease, target);
    }

    private async Task ForwardAsync(HttpContext http, InstalledModule module, ModuleLease lease, string target)
    {
        using var limit = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, http.RequestAborted);
        using var request = CreateRequest(http, target);
        var body = HasBody(http) ? new Body(http, limit) : null;
        if (body is not null)
        {
            request.Content = body;
            CopyHeaders(http.Request.Headers, request);
        }
        else
        {
            limit.CancelAfter(AnswerWithin);
        }

        HttpResponseMessage response;
        try
        {
            response = await lease.Http.SendAsync(request, either.Token);
        }
        catch (Exception) when (http.RequestAborted.IsCancellationRequested)
        {
            return;
        }
        catch (Exception) when (body?.Failure is { } failure)
        {
            if (failure is BadHttpRequestException { StatusCode: not StatusCodes.Status413PayloadTooLarge } bad)
                await ProblemAsync(http, bad.StatusCode, "Die Anfrage kam nicht vollständig an.");
            else if (failure is BadHttpRequestException or RejectedException)
                await TooLargeAsync(http);
            else
                http.Abort();
            return;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Modul {ModuleId} hat nicht rechtzeitig geantwortet", module.Id);
            await ProblemAsync(
                http, StatusCodes.Status504GatewayTimeout, $"„{module.Name}“ hat nicht rechtzeitig geantwortet.");
            return;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Modul {ModuleId} hat die Anfrage abgebrochen", module.Id);
            await ProblemAsync(
                http, StatusCodes.Status502BadGateway, $"„{module.Name}“ ist abgestürzt. Versuch es noch einmal.");
            return;
        }

        using (response)
            await AnswerAsync(http, module, response, limit, either.Token);
    }

    private static HttpRequestMessage CreateRequest(HttpContext http, string target)
    {
        var request = new HttpRequestMessage(
            new HttpMethod(http.Request.Method),
            new Uri("http://localhost" + target, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        CopyHeaders(http.Request.Headers, request);

        var user = http.RequestServices.GetService<ICurrentUser>() ?? new CurrentUser(new HttpContextAccessor { HttpContext = http });
        request.Headers.Add(ModuleProtocol.User, user.Id.ToString("D"));
        request.Headers.Add(ModuleProtocol.UserName, Uri.EscapeDataString(user.Name));
        request.Headers.Add(ModuleProtocol.Caller, http.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            ? ModuleProtocol.CallerSession
            : ModuleProtocol.CallerToken);
        // Zuordnen lassen sich Rollen noch nicht.
        request.Headers.Add(ModuleProtocol.Roles, "");
        return request;
    }

    private static void CopyHeaders(IHeaderDictionary source, HttpRequestMessage request)
    {
        var connection = NamedIn(source.Connection);
        foreach (var (name, values) in source)
        {
            if (ConnectionHeaders.Contains(name) || PrivateHeaders.Contains(name) || connection.Contains(name)
                || name.StartsWith(ModuleProtocol.HeaderPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            // Was den Body beschreibt, nimmt .NET nur dort an, alles andere nur an der Anfrage.
            if (request.Content is null)
                request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            else if (!request.Headers.Contains(name))
                request.Content.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
        }
    }

    private async Task AnswerAsync(
        HttpContext http, InstalledModule module, HttpResponseMessage response, CancellationTokenSource limit,
        CancellationToken ct)
    {
        http.Response.StatusCode = (int)response.StatusCode;
        var connection = NamedIn(new StringValues([.. response.Headers.Connection]));
        foreach (var (name, values) in response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated))
            if (!ConnectionHeaders.Contains(name) && !ForbiddenAnswers.Contains(name) && !connection.Contains(name)
                && !name.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                http.Response.Headers[name] = new StringValues([.. values]);

        // Mit Länge ist es eine Datei und hat ein Ende. Ohne sie läse eine abgelaufene Sitzung sonst ewig mit.
        limit.CancelAfter(response.Content.Headers.ContentLength is null ? MaxStream : Timeout.InfiniteTimeSpan);
        try
        {
            // Sofort, denn bis zum ersten Stück kann es dauern.
            await http.Response.StartAsync(ct);
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            var chunk = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(chunk, ct)) > 0)
            {
                await http.Response.Body.WriteAsync(chunk.AsMemory(0, read), ct);
                await http.Response.Body.FlushAsync(ct);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            if (ex is not OperationCanceledException && !http.RequestAborted.IsCancellationRequested)
                logger.LogWarning(ex, "Die Antwort von Modul {ModuleId} brach mittendrin ab", module.Id);
            // Eine halbe Antwort darf nicht als fertig ankommen.
            http.Abort();
        }
    }

    private static HashSet<string> NamedIn(StringValues connection) => new(
        connection.SelectMany(value => (value ?? "").Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
        StringComparer.OrdinalIgnoreCase);

    private static bool HasBody(HttpContext http)
        => http.Request.ContentLength is not 0
            && (http.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? http.Request.ContentLength > 0);

    private static Task TooLargeAsync(HttpContext http)
        => ProblemAsync(http, StatusCodes.Status413PayloadTooLarge, "Die Anfrage ist zu groß, erlaubt sind 30 MB.");

    private static Task ProblemAsync(HttpContext http, int status, string detail)
        => Results.Problem(detail: detail, statusCode: status).ExecuteAsync(http);

    /// <summary>
    /// Der Body auf dem Weg zum Modul. Die Frist läuft nur, solange das Modul am Zug ist: beim Annehmen jedes Stücks und nach
    /// dem letzten. Wie schnell der Nutzer hochlädt, zählt nicht.
    /// </summary>
    private sealed class Body(HttpContext http, CancellationTokenSource limit) : HttpContent
    {
        /// <summary>Warum sich der Body nicht lesen ließ; null, wenn es am Modul lag.</summary>
        public Exception? Failure { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = await ReadAsync(chunk, ct)) > 0)
            {
                total += read;
                if (total > ModuleProtocol.MaxBodyBytes)
                    throw Failure = new RejectedException("Zu groß.", StatusCodes.Status413PayloadTooLarge);
                limit.CancelAfter(AnswerWithin);
                await stream.WriteAsync(chunk.AsMemory(0, read), ct);
                await stream.FlushAsync(ct);
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            limit.CancelAfter(AnswerWithin);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = http.Request.ContentLength ?? 0;
            return http.Request.ContentLength is not null;
        }

        private async Task<int> ReadAsync(byte[] chunk, CancellationToken ct)
        {
            try
            {
                return await http.Request.Body.ReadAsync(chunk, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failure = ex;
                throw;
            }
        }
    }
}
