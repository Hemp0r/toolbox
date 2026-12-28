using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>
/// Reicht Anfragen an ein Modul im eigenen Prozess durch. Anmeldung und Zugriff sind vorher geprüft; hier geht es darum,
/// dass weder der Nutzer das Modul noch das Modul den Browser des Nutzers über den Kern täuschen kann.
/// </summary>
public sealed class ModuleForwarder(
    ModuleProcesses processes, ModuleRoles roles, HeavyTurn turn, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<ModuleForwarder> logger)
{
    // Cloudflare wartet nur 100 Sekunden auf den Anfang der Antwort.
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(90);

    // Danach fragt der Browser neu an und zeigt dabei, dass er noch darf.
    private static readonly TimeSpan MaxStream = TimeSpan.FromMinutes(10);

    // Sonst hielte ein offener Stream das Ende der Toolbox 30 Sekunden auf. Kurze Antworten ohne Länge kommen noch durch.
    private static readonly TimeSpan StreamEndsWithin = TimeSpan.FromSeconds(5);

    // Bricht eine schwere Aufgabe ab, erfährt der Kern nicht, wann ihr Rechenprozess weg ist und sein Speicher frei.
    private static readonly TimeSpan ComputingEndsWithin = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Setzt der Rahmen bei Anfragen, die er für die Webseite eines Moduls stellt. Darin steht der Nutzer, für den sie offen ist.
    /// </summary>
    public const string PageHeader = "Toolbox-Page";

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

    /// <summary>
    /// Nur das kommt von einem Modul zurück. Alles andere fehlt, denn viele Kopfzeilen wirken auf die ganze Adresse der Toolbox
    /// oder steuern den Proxy davor, und es kommen neue dazu. Kein <c>X-Accel-Redirect</c>: Damit lieferte nginx fremde Dateien.
    /// </summary>
    private static readonly HashSet<string> AllowedAnswers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept-Ranges", "Allow", "Cache-Control", "Content-Disposition", "Content-Encoding", "Content-Language",
        "Content-Length", "Content-Location", "Content-Range", "Content-Type", "ETag", "Expires", "Last-Modified", "Location",
        "Retry-After", "Vary", "X-Accel-Buffering",
    };

    public async Task ForwardAsync(HttpContext http, InstalledModule module)
    {
        // Unverändert, nie aus Request.Path neu gebaut: Aus "%252e%252e" würde dabei "%2e%2e", das Modul läse es als ".."
        // und ein Nutzer käme mit dem Geheimnis des Kerns an "/_toolbox/…".
        var target = http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget;
        if (!target.StartsWith('/'))
        {
            await ProblemAsync(http, StatusCodes.Status400BadRequest, T($"This form of address does not work here."));
            return;
        }
        // In einem anderen Fenster hat sich jemand anderes angemeldet. Was diese Seite speichert, gehörte sonst ihm.
        if (Guid.TryParse(http.Request.Headers[PageHeader], out var user)
            && http.User.FindFirst(ToolboxClaims.UserId)?.Value is { } current && Guid.Parse(current) != user)
        {
            await ProblemAsync(
                http, StatusCodes.Status409Conflict, T($"Someone else is signed in to this browser now. Reload the page."));
            return;
        }
        if (http.Request.ContentLength > ModuleProtocol.MaxBodyBytes)
        {
            await TooLargeAsync(http);
            return;
        }

        // Zählt ab hier, also auch das Warten auf den Platz und das Wecken.
        var arrived = time.GetTimestamp();
        var heavy = IsHeavy(http, module);
        IDisposable? place = null;
        ModuleLease? lease = null;
        // Ohne ganze Antwort rechnet das Modul vielleicht noch.
        var finished = true;
        try
        {
            while (lease is null)
            {
                // Vor dem Wecken: Wer wartet, soll keinen Speicher belegen.
                if (heavy)
                    place ??= await turn.EnterAsync(module.Id, http.RequestAborted);
                lease = await processes.AcquireAsync(module.Id, http.RequestAborted);
                // Kam inzwischen ein Update, zählt, was in der neuen Version steht.
                if (heavy || !IsHeavy(http, lease.Module))
                    continue;
                heavy = true;
                lease.Dispose();
                lease = null;
            }
            finished = false;
            finished = await ForwardAsync(http, module, lease, target, heavy ? arrived : null);
        }
        catch (RejectedException ex)
        {
            await RefuseAsync(http, ex);
        }
        finally
        {
            lease?.Dispose();
            if (finished)
                place?.Dispose();
            else if (place is not null)
                _ = GiveBackLaterAsync(place);
        }
    }

    private async Task GiveBackLaterAsync(IDisposable place)
    {
        await Task.Delay(ComputingEndsWithin, time);
        place.Dispose();
    }

    /// <summary>
    /// Ob die Anfrage auf einen Eintrag unter "heavy" passt, so großzügig verglichen, wie ein Modul Routen erkennt. Sonst ließe sich
    /// die Sperre mit einer anderen Schreibweise umgehen.
    /// </summary>
    private static bool IsHeavy(HttpContext http, InstalledModule module)
    {
        // Der Kern hat die Adresse schon so aufgelöst wie gleich das Modul. Die ersten beiden Teile sind "api" und die ID.
        var path = '/' + string.Join('/', http.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(2));
        // Auf HEAD antworten manche Module wie auf GET.
        var method = HttpMethods.IsHead(http.Request.Method) ? HttpMethods.Get : http.Request.Method;
        return module.Manifest!.Heavy.Any(route => route.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
            && route.Method.Equals(method, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="arrived">Nur bei einer schweren Aufgabe: wann die Anfrage kam. Ab da zählt die Frist, auch beim Hochladen.</param>
    /// <returns>false, wenn das Modul womöglich noch an der Anfrage arbeitet.</returns>
    private async Task<bool> ForwardAsync(
        HttpContext http, InstalledModule module, ModuleLease lease, string target, long? arrived)
    {
        var heavy = arrived is not null;
        using var limit = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, lease.Ending, http.RequestAborted);
        using var request = CreateRequest(
            http, target, await roles.HeaderAsync(http.User, lease.Module, http.RequestAborted));
        var body = HasBody(http) ? new Body(http, heavy ? null : limit) : null;
        if (body is not null)
        {
            request.Content = body;
            CopyHeaders(http.Request.Headers, request);
        }
        else
        {
            // Auch ein leerer Body hat einen Typ, und das Modul unterscheidet danach.
            if (http.Request.ContentType is not null)
            {
                request.Content = new ByteArrayContent([]);
                CopyHeaders(http.Request.Headers, request);
            }
            limit.CancelAfter(AnswerWithin);
        }
        if (arrived is { } start)
        {
            var left = HeavyTurn.MaxDuration - time.GetElapsedTime(start);
            left = left > TimeSpan.Zero ? left : TimeSpan.Zero;
            limit.CancelAfter(left);
            request.Headers.Add(ModuleProtocol.Heavy, ((int)left.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        }

        HttpResponseMessage response;
        try
        {
            response = await lease.Http.SendAsync(request, either.Token);
        }
        catch (Exception) when (http.RequestAborted.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception) when (lease.Refusal is not null)
        {
            await RefuseAsync(http, lease.Refusal!);
            return false;
        }
        catch (Exception) when (body?.Failure is { } failure)
        {
            if (failure is BadHttpRequestException { StatusCode: not StatusCodes.Status413PayloadTooLarge } bad)
                await ProblemAsync(http, bad.StatusCode, T($"The request did not arrive completely."));
            else if (failure is BadHttpRequestException or RejectedException)
                await TooLargeAsync(http);
            else
                http.Abort();
            return false;
        }
        catch (OperationCanceledException) when (heavy && body is { Finished: false })
        {
            // Nicht das Modul war zu langsam, sondern das Hochladen.
            await ProblemAsync(http, StatusCodes.Status408RequestTimeout, T($"The request did not arrive completely."));
            return false;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Module {ModuleId} did not answer in time", module.Id);
            await ProblemAsync(http, ModuleErrors.TooSlow(module));
            return false;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Module {ModuleId} aborted the request", module.Id);
            await lease.WaitForEndAsync(http.RequestAborted);
            await ProblemAsync(http, ModuleErrors.Crashed(module));
            return false;
        }

        using (response)
            return await AnswerAsync(http, module, lease, response, heavy, limit, either.Token);
    }

    private static Task RefuseAsync(HttpContext http, RejectedException reason)
    {
        if (reason.Status == StatusCodes.Status503ServiceUnavailable)
            http.Response.Headers.RetryAfter = "5";
        return ProblemAsync(http, reason);
    }

    private static HttpRequestMessage CreateRequest(HttpContext http, string target, string roles)
    {
        var request = new HttpRequestMessage(
            new HttpMethod(http.Request.Method),
            new Uri("http://localhost" + target, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        CopyHeaders(http.Request.Headers, request);

        request.AddCaller(http.User, http.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
            ? ModuleProtocol.CallerSession
            : ModuleProtocol.CallerToken, roles);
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

    /// <returns>false, wenn die Antwort nicht bis zum Ende kam.</returns>
    internal async Task<bool> AnswerAsync(
        HttpContext http, InstalledModule module, ModuleLease lease, HttpResponseMessage response, bool heavy,
        CancellationTokenSource limit, CancellationToken ct)
    {
        // Der Browser folgte beim Hochladen von selbst, bei 307 mit Methode, Body und Cookie. Das Modul löste so als der Nutzer
        // Anfragen an den Kern aus. Beim Herunterladen verließe er die Toolbox, und die Kopfzeile des Rahmens fehlt dort.
        if ((int)response.StatusCode is >= 300 and < 400 && response.StatusCode != HttpStatusCode.NotModified
            && (http.Request.Headers.ContainsKey(PageHeader) || http.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)))
        {
            await ProblemAsync(http, StatusCodes.Status502BadGateway, T($"The module tried to redirect. That does not work in the browser."));
            return false;
        }

        http.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated))
            // Andere Zeichen nimmt Kestrel nicht an, dann scheiterte die ganze Antwort.
            if (AllowedAnswers.Contains(name) && values.All(value => value.All(c => c is >= ' ' and <= '~')))
                http.Response.Headers[name] = new StringValues([.. values]);

        // Mit Länge ist es eine Datei und hat ein Ende. Ohne sie läse eine abgelaufene Sitzung sonst ewig mit.
        var endless = response.Content.Headers.ContentLength is null;
        limit.CancelAfter(endless && !heavy ? MaxStream : Timeout.InfiniteTimeSpan);
        using var stopping = endless
            ? lifetime.ApplicationStopping.Register(() => limit.CancelAfter(StreamEndsWithin)) : default;
        var recipient = new HeavyRecipient(http.Response.Body, time);
        try
        {
            // Sofort, denn bis zum ersten Stück kann es dauern.
            await http.Response.StartAsync(ct);
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            var chunk = new byte[81920];
            int read;
            while ((read = await ReadPieceAsync(source, chunk)) > 0)
            {
                if (heavy)
                    LimitTo(recipient.Left);
                await recipient.SendAsync(chunk.AsMemory(0, read), ct);
            }
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            if (ex is not OperationCanceledException && lease.Refusal is null && !http.RequestAborted.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The answer of module {ModuleId} broke off halfway through", module.Id);
                await lease.WaitForEndAsync(http.RequestAborted);
            }
            else if (heavy && recipient.Waiting && limit.IsCancellationRequested)
            {
                logger.LogInformation("The answer of module {ModuleId} was not accepted in time and was cut off", module.Id);
            }
            // Eine halbe Antwort darf nicht als fertig ankommen.
            http.Abort();
            return false;
        }

        // Wer rechnet, belegt den Platz für alle, deshalb zählt dort jedes Stück einzeln, für das Modul und für den Empfänger.
        ValueTask<int> ReadPieceAsync(Stream source, byte[] chunk)
        {
            if (heavy)
                LimitTo(HeavyTurn.MaxDuration);
            return source.ReadAsync(chunk, ct);
        }

        // Endet die Toolbox, gilt schon eine kürzere Frist.
        void LimitTo(TimeSpan within)
        {
            if (!lifetime.ApplicationStopping.IsCancellationRequested)
                limit.CancelAfter(within);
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
        => ProblemAsync(http, StatusCodes.Status413PayloadTooLarge, T($"The request is too large, 30 MB are allowed."));

    private static Task ProblemAsync(HttpContext http, RejectedException ex) => ProblemAsync(http, ex.Status, ex.Explanation);

    private static Task ProblemAsync(HttpContext http, int status, Text detail)
        => Results.Problem(detail: detail.ToString(), statusCode: status).ExecuteAsync(http);

    /// <summary>
    /// Der Body auf dem Weg zum Modul. Die Frist läuft nur, solange das Modul am Zug ist: beim Annehmen jedes Stücks und nach
    /// dem letzten. Wie schnell der Nutzer hochlädt, zählt nicht.
    /// </summary>
    /// <param name="limit">null bei schweren Aufgaben: Dort läuft eine Frist für alles, auch für das Hochladen.</param>
    private sealed class Body(HttpContext http, CancellationTokenSource? limit) : HttpContent
    {
        /// <summary>Ob der Nutzer alles geschickt hat.</summary>
        public bool Finished { get; private set; }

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
                    throw Failure = new RejectedException("Too large.", StatusCodes.Status413PayloadTooLarge);
                limit?.CancelAfter(AnswerWithin);
                await stream.WriteAsync(chunk.AsMemory(0, read), ct);
                await stream.FlushAsync(ct);
                limit?.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            Finished = true;
            limit?.CancelAfter(AnswerWithin);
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
