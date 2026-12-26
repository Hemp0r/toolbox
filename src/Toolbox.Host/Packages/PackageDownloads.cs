using System.Net;
using System.Security.Cryptography;

namespace Toolbox.Host.Packages;

/// <summary>
/// Lädt Programme nach, die ein Modul in seinem Manifest nennt. Es gibt dafür kein Skript des Moduls: Was geladen wird, sieht
/// der Admin vorher, und gelten lässt der Kern nur genau diese Datei.
/// </summary>
/// <param name="handler">Siehe <see cref="CreateHandler"/>. Weiterleitungen darf er nicht selbst folgen.</param>
public sealed class PackageDownloads(HttpMessageHandler handler, TimeProvider time) : IDisposable
{
    /// <summary>Neben dem Programm, damit das nächste Update weiß, was schon da ist.</summary>
    private const string HashFile = ".sha256";

    private const int MaxRedirects = 5;
    private static readonly TimeSpan Within = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
    };

    /// <returns>Für welches Programm es auf dieser Architektur keine Datei gibt; null, wenn alles da ist.</returns>
    public static string? FindMissing(IReadOnlyList<ModuleDownload> downloads, string arch)
        => downloads.Select(download => download.Name).Except(downloads.Where(d => d.Arch == arch).Select(d => d.Name)).FirstOrDefault();

    /// <summary>Legt jedes Programm nach bin/&lt;name&gt;/. Bei einem Fehler bleibt von keinem etwas übrig.</summary>
    /// <param name="left">Was nach dem Paket selbst noch an Platz und Dateien erlaubt ist.</param>
    /// <param name="reuse">Das bisherige Paket. Was dort mit derselben Prüfsumme liegt, wird kopiert statt geladen.</param>
    /// <exception cref="PackageException">Es ließ sich nicht laden oder ist nicht das, was im Manifest steht.</exception>
    public async Task AddAsync(
        string packageFolder, IReadOnlyList<ModuleDownload> downloads, string arch, PackageLimits left, string? reuse, CancellationToken ct)
    {
        if (FindMissing(downloads, arch) is { } missing)
            throw Missing(missing, arch);
        var added = new List<string>();
        foreach (var download in downloads.Where(download => download.Arch == arch))
        {
            var programs = Path.Combine(packageFolder, ModuleManifest.ProgramFolder);
            PackageWriter.CreateFolder(programs);
            if (Directory.GetFileSystemEntries(programs)
                .Any(entry => Path.GetFileName(entry).Equals(download.Name, StringComparison.OrdinalIgnoreCase)))
                throw new PackageException($"„{download.Name}“ soll nachgeladen werden, liegt aber schon im Paket.");

            var target = Path.Combine(programs, download.Name);
            PackageWriter.CreateFolder(target);
            added.Add(target);
            var writer = new PackageWriter(target, left, _ => true);
            writer.Reserve(HashFile);
            try
            {
                if (reuse is null || !await CopyAsync(Path.Combine(reuse, ModuleManifest.ProgramFolder, download.Name), download, writer, ct))
                    await LoadAsync(download, packageFolder + ".download", writer, left, ct);
                await File.WriteAllTextAsync(Path.Combine(target, HashFile), download.Sha256, ct);
            }
            catch (Exception ex)
            {
                foreach (var folder in added)
                    Directory.Delete(folder, recursive: true);
                // Was beim Entpacken auffällt, nennt nur die Datei darin.
                if (ex is PackageException && !ex.Message.Contains($"„{download.Name}“"))
                    throw new PackageException($"„{download.Name}“: {ex.Message}", ex);
                throw;
            }
            left = left with { UnpackedBytes = left.UnpackedBytes - writer.Bytes, Files = left.Files - writer.Files };
        }
    }

    public static PackageException Missing(string name, string arch) => new($"„{name}“ gibt es nicht für {arch}.");

    public void Dispose() => _http.Dispose();

    /// <returns>false, wenn dort etwas anderes liegt oder jemand daran war.</returns>
    private static async Task<bool> CopyAsync(string from, ModuleDownload download, PackageWriter writer, CancellationToken ct)
    {
        var hash = Path.Combine(from, HashFile);
        if (!File.Exists(hash) || await File.ReadAllTextAsync(hash, ct) != download.Sha256
            || new DirectoryInfo(from).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(entry => entry.LinkTarget is not null))
            return false;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(file => file != hash))
        {
            await using var content = File.OpenRead(file);
            await writer.AddFileAsync(Path.GetRelativePath(from, file).Replace(Path.DirectorySeparatorChar, '/'), content, ct);
        }
        return true;
    }

    private async Task LoadAsync(
        ModuleDownload download, string temporary, PackageWriter writer, PackageLimits left, CancellationToken ct)
    {
        try
        {
            await FetchAsync(download, temporary, ct);
            // Nach der Adresse im Manifest, denn nur die hat der Admin gesehen.
            var path = download.Url.AbsolutePath;
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await writer.AddZipAsync(temporary, ct);
            }
            else if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            {
                await TarArchive.UnpackAsync(temporary, writer, left, ct);
            }
            else
            {
                await using var content = File.OpenRead(temporary);
                await writer.AddFileAsync(download.Name, content, ct);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Danach liegt dort genau die Datei aus dem Manifest. Meldungen nennen nur den Host, in der Adresse kann ein Schlüssel stehen.</summary>
    private async Task FetchAsync(ModuleDownload download, string file, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(Within, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        var host = download.Url.Host;
        try
        {
            using var response = await FollowAsync(download, either.Token);
            host = response.RequestMessage?.RequestUri?.Host ?? host;
            await using var content = await response.Content.ReadAsStreamAsync(either.Token);
            await using var target = File.Create(file);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await content.ReadAsync(buffer, either.Token)) > 0)
            {
                if ((total += read) > download.Size)
                    throw new PackageException($"„{download.Name}“ von {host} ist größer als angegeben.");
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), either.Token);
            }
            if (total < download.Size)
                throw new PackageException($"„{download.Name}“ von {host} ist kleiner als angegeben.");
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != download.Sha256)
                throw new PackageException($"„{download.Name}“ von {host} hat eine andere Prüfsumme als angegeben.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PackageException($"„{download.Name}“ von {host} zu laden dauerte länger als 10 Minuten.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException)
        {
            var reason = (ex as HttpRequestException)?.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Der Name ist nicht bekannt.",
                HttpRequestError.ConnectionError => "Keine Verbindung.",
                HttpRequestError.SecureConnectionError => "Die Verbindung ist nicht sicher, etwa wegen des Zertifikats.",
                _ => "Die Verbindung brach ab.",
            };
            throw new PackageException($"„{download.Name}“ ließ sich von {host} nicht laden: {reason}", ex);
        }
    }

    private async Task<HttpResponseMessage> FollowAsync(ModuleDownload download, CancellationToken ct)
    {
        var url = download.Url;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Toolbox");
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.OK)
                return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
                    throw new PackageException($"„{download.Name}“: {url.Host} antwortet mit {(int)response.StatusCode}.");
                if (redirects == MaxRedirects)
                    throw new PackageException($"„{download.Name}“: {download.Url.Host} schickt über mehr als {MaxRedirects} Weiterleitungen.");
                url = new Uri(url, location);
                if (url.Scheme != Uri.UriSchemeHttps)
                    throw new PackageException($"„{download.Name}“: {download.Url.Host} leitet zu {url.Host} ohne https weiter.");
            }
        }
    }
}
