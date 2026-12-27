using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Toolbox.Host.Packages;

/// <summary>
/// Lädt Dateien aus dem Netz, nur über https. Meldungen nennen Datei, Host und Grund: In der Adresse kann ein Schlüssel stehen,
/// und was die Gegenseite schreibt, gehört nicht hinein.
/// </summary>
/// <param name="anywhere">Siehe <see cref="CreateHandler"/>. Weiterleitungen darf er nicht selbst folgen.</param>
/// <param name="internet">
/// Kommt nie ins Heimnetz. Ein eigener, denn eine offene Verbindung dorthin benutzte er sonst für jede Quelle weiter.
/// </param>
public sealed class HttpsDownload(HttpMessageHandler anywhere, HttpMessageHandler internet, TimeProvider time) : IDisposable
{
    private const int MaxRedirects = 5;
    private static readonly TimeSpan FileWithin = TimeSpan.FromMinutes(10);

    private readonly HttpClient _anywhere = new(anywhere) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _internet = new(internet) { Timeout = Timeout.InfiniteTimeSpan };

    /// <param name="mayGoHome">false: nur ins Internet, siehe <see cref="HomeNetwork"/>.</param>
    public static SocketsHttpHandler CreateHandler(bool mayGoHome) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        ConnectCallback = mayGoHome ? null : HomeNetwork.StayOut(Dns.GetHostAddressesAsync, HomeNetwork.ConnectAsync),
    };

    /// <summary>Danach liegt in <paramref name="file"/> genau die beschriebene Datei. Nach einem Fehler kann dort ein Rest liegen.</summary>
    /// <param name="reach">Gilt auch für jede Weiterleitung.</param>
    /// <param name="progress">Bekommt nach jedem Stück, wie viel schon da ist.</param>
    /// <exception cref="PackageException">Sie ließ sich nicht laden oder ist eine andere.</exception>
    public Task FetchAsync(
        string name, Uri url, string sha256, long size, string file, NetworkReach reach, CancellationToken ct,
        Action<long>? progress = null)
        => GuardAsync(name, url, FileWithin, T($"10 minutes"), async (host, limited) =>
        {
            using var response = await FollowAsync(name, url, null, reach, limited);
            host.Value = response.RequestMessage?.RequestUri?.Host ?? host.Value;
            await using var content = await response.Content.ReadAsStreamAsync(limited);
            await using var target = File.Create(file);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await ReceiveAsync(content, buffer, limited)) > 0)
            {
                if ((total += read) > size)
                    throw Failed(T($"“{name}” from {host.Value} is larger than stated."));
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), limited);
                progress?.Invoke(total);
            }
            if (total < size)
                throw Failed(T($"“{name}” from {host.Value} is smaller than stated."));
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256)
                throw Failed(T($"“{name}” from {host.Value} has a different checksum than stated."));
            return true;
        }, ct);

    /// <summary>Liest eine kleine Datei in den Speicher.</summary>
    /// <param name="etag">Kennzeichen der Fassung, die der Aufrufer schon hat.</param>
    /// <returns>null, wenn sie sich seitdem nicht geändert hat.</returns>
    /// <exception cref="PackageException">Sie ließ sich nicht laden.</exception>
    public Task<TextAnswer?> ReadAsync(string name, Uri url, string? etag, int max, TimeSpan within, NetworkReach reach, CancellationToken ct)
        => GuardAsync<TextAnswer?>(name, url, within, T($"{within.TotalSeconds:0} seconds"), async (host, limited) =>
        {
            using var response = await FollowAsync(name, url, etag, reach, limited);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return null;
            host.Value = response.RequestMessage?.RequestUri?.Host ?? host.Value;
            await using var content = await response.Content.ReadAsStreamAsync(limited);
            var buffer = new byte[max + 1];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = await ReceiveAsync(content, buffer.AsMemory(total), limited)) > 0)
                total += read;
            return total > max
                ? throw Failed(T($"“{name}” from {host.Value} is larger than {max >> 20} MB."))
                : new TextAnswer(buffer[..total], response.Headers.ETag?.ToString());
        }, ct);

    public void Dispose()
    {
        _anywhere.Dispose();
        _internet.Dispose();
    }

    // Ein Abbruch mitten im Inhalt sieht sonst aus wie eine volle Platte.
    private static async ValueTask<int> ReceiveAsync(Stream content, Memory<byte> buffer, CancellationToken ct)
    {
        try
        {
            return await content.ReadAsync(buffer, ct);
        }
        catch (IOException ex) when (ex is not HttpIOException)
        {
            throw new HttpRequestException(ex.Message, ex);
        }
    }

    private async Task<TResult> GuardAsync<TResult>(
        string name, Uri url, TimeSpan within, Text duration, Func<AnsweringHost, CancellationToken, Task<TResult>> load, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(within, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        var host = new AnsweringHost(url.Host);
        try
        {
            return await load(host, either.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Failed(T($"Downloading “{name}” from {host.Value} took longer than {duration}."), ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException)
        {
            var reason = (ex as HttpRequestException)?.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => T($"The name is unknown."),
                HttpRequestError.ConnectionError => T($"No connection."),
                HttpRequestError.SecureConnectionError => T($"The connection is not secure, for example because of the certificate."),
                _ => T($"The connection was lost."),
            };
            throw Failed(T($"“{name}” could not be downloaded from {host.Value}: {reason}"), ex);
        }
    }

    private static PackageException Failed(Text explanation, Exception? inner = null) => new(explanation, inner) { NamesFile = true };

    /// <returns>Eine Antwort mit 200, oder mit 304, wenn <paramref name="etag"/> noch stimmt.</returns>
    private async Task<HttpResponseMessage> FollowAsync(
        string name, Uri start, string? etag, NetworkReach reach, CancellationToken ct)
    {
        var url = start;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Toolbox");
            if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var known))
                request.Headers.IfNoneMatch.Add(known);
            var response = await SendAsync(name, request, reach, ct);
            if (response.StatusCode == HttpStatusCode.OK
                || response.StatusCode == HttpStatusCode.NotModified && request.Headers.IfNoneMatch.Count > 0)
                return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
                    throw new PackageException(T($"“{name}”: {url.Host} answers with {(int)response.StatusCode}."))
                    { NamesFile = true, NotFound = response.StatusCode == HttpStatusCode.NotFound };
                if (redirects == MaxRedirects)
                    throw Failed(T($"“{name}”: {start.Host} redirects more than {MaxRedirects} times."));
                url = new Uri(url, location);
                if (url.Scheme != Uri.UriSchemeHttps)
                    throw Failed(T($"“{name}”: {start.Host} redirects to {url.Host} without https."));
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        string name, HttpRequestMessage request, NetworkReach reach, CancellationToken ct)
    {
        var url = request.RequestUri!;
        try
        {
            return await (reach.MayGoHome(url) ? _anywhere : _internet).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex) when (ex.InnerException is HomeNetworkException)
        {
            throw new PackageException(
                T($"“{name}”: {url.Authority} is in the home network. A source must not lead there."), ex) { NamesFile = true, AtHome = url };
        }
    }

    public sealed record TextAnswer(byte[] Content, string? ETag);

    // Nach einer Weiterleitung liefert ein anderer, und den nennt die Meldung.
    private sealed class AnsweringHost(string value)
    {
        public string Value { get; set; } = value;
    }
}
