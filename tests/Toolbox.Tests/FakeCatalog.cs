using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Ein Katalog auf einem echten Server mit https, wie ihn GitHub ausliefert: mit ETag und Weiterleitung.</summary>
internal sealed class FakeCatalog : IAsyncDisposable
{
    private readonly WebApplication _server;
    private readonly ConcurrentDictionary<string, JsonArray> _modules = new();
    private readonly ConcurrentDictionary<string, string> _files = new();
    private readonly Lock _changing = new();
    private readonly string _origin;
    private int _connections;

    private FakeCatalog(WebApplication server)
    {
        _server = server;
        _origin = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()
            .Replace("127.0.0.1", "localhost");
        Address = new Uri(_origin + "/raw/katalog/toolbox.json");
    }

    public static async Task<FakeCatalog> StartAsync()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        FakeCatalog? catalog = null;
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(kestrel => kestrel.Listen(
            IPAddress.Loopback, 0, listen =>
            {
                listen.Use(next => connection =>
                {
                    Interlocked.Increment(ref catalog!._connections);
                    return next(connection);
                });
                listen.UseHttps(CreateCertificate());
            }));
        var server = builder.Build();
        server.Run(http => catalog!.AnswerAsync(http));
        await server.StartAsync(TestContext.Current.CancellationToken);
        return catalog = new FakeCatalog(server);
    }

    public Uri Address { get; }

    /// <summary>Auch solche, über die nie eine Anfrage kam.</summary>
    public int Connections => _connections;

    /// <summary>Alle Anfragen, auch die nach einer Weiterleitung.</summary>
    public ConcurrentQueue<(string Path, IHeaderDictionary Headers)> Requests { get; } = new();

    public int ListRequests => Requests.Count(request => request.Path == "/liste");

    /// <summary>Statt der Liste des Katalogs.</summary>
    public Func<HttpContext, Task>? Answer { get; set; }

    /// <summary>Statt der Liste eines Repositorys, nach dessen Namen.</summary>
    public ConcurrentDictionary<string, Func<HttpContext, Task>> RepositoryAnswers { get; } = new();

    /// <summary>Adresse eines weiteren Repositorys auf diesem Server, wie ein Admin sie einträgt.</summary>
    /// <param name="name">Etwa "berta/wetter" oder "berta/wetter#dev".</param>
    public string Repository(string name)
    {
        _modules.GetOrAdd(name, _ => []);
        return $"{_origin}/{name}";
    }

    public int RequestsOf(string repository) => Requests.Count(request => request.Path == "/roh/" + repository.Replace('#', '/'));

    /// <summary>Statt der Pakete.</summary>
    public Func<HttpContext, Task>? AnswerPackage { get; set; }

    /// <summary>Nimmt das Paket in die Liste auf. Ohne eigene Angaben stimmen alle mit dem Paket überein.</summary>
    /// <param name="change">Ändert den Eintrag dieser Version.</param>
    /// <param name="repository">null: im Katalog der Toolbox.</param>
    public void Offer(
        string id, string version, string zipFile, Action<JsonObject>? change = null, string? name = null, string description = "Zum Testen",
        string? repository = null)
    {
        var content = File.ReadAllBytes(zipFile);
        var path = $"/pakete/{Guid.NewGuid():n}.zip";
        _files[path] = zipFile;
        var entry = new JsonObject
        {
            ["version"] = version,
            ["contract"] = ContractOf(zipFile),
            ["url"] = _origin + path,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content)),
            ["size"] = content.Length,
        };
        change?.Invoke(entry);
        lock (_changing)
        {
            var modules = _modules.GetOrAdd(repository ?? "", _ => []);
            if (modules.FirstOrDefault(module => (string?)module!["id"] == id) is not { } module)
                modules.Add(module = new JsonObject
                {
                    ["id"] = id, ["name"] = name ?? id, ["description"] = description, ["versions"] = new JsonArray(),
                });
            module["versions"]!.AsArray().Add(entry);
        }
    }

    /// <summary>Snippets braucht mehr als die Testpakete. Kaputte bekommen den kleinsten.</summary>
    private static string ContractOf(string zipFile)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            using var manifest = zip.GetEntry(ModuleManifest.FileName)!.Open();
            using var content = new MemoryStream();
            manifest.CopyTo(content);
            return ModuleManifest.Parse(content.ToArray()).Contract.ToString();
        }
        catch (Exception ex) when (ex is InvalidDataException or PackageException)
        {
            return "1.0";
        }
    }

    public void Clear(string repository = "")
    {
        lock (_changing)
            _modules.GetOrAdd(repository, _ => []).Clear();
    }

    /// <summary>Lädt wie im Betrieb, nimmt aber das Zertifikat dieses Servers an.</summary>
    /// <param name="internet">Kennt weitere Namen. Ohne es ist jeder Server im Test einer im Heimnetz.</param>
    public static HttpsDownload CreateDownload(TimeProvider time, FakeInternet? internet = null)
    {
        internet ??= new FakeInternet();
        return new HttpsDownload(Create(mayGoHome: true), Create(mayGoHome: false), time);

        SocketsHttpHandler Create(bool mayGoHome)
        {
            var handler = HttpsDownload.CreateHandler(mayGoHome);
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            handler.ConnectCallback = mayGoHome
                ? async (context, ct) => await FakeInternet.ConnectAsync(new IPEndPoint(IPAddress.Loopback, context.DnsEndPoint.Port), ct)
                : HomeNetwork.StayOut(internet.ResolveAsync, FakeInternet.ConnectAsync);
            return handler;
        }
    }

    internal static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    /// <summary>Ein Kern, der diesen Katalog benutzt.</summary>
    public void Use(ToolboxFactory factory) => factory.Settings["Modules:Catalog"] = Address.ToString();

    public async ValueTask DisposeAsync()
    {
        await _server.StopAsync(new CancellationToken(canceled: true));
        await _server.DisposeAsync();
    }

    private static string PathOf(string repository)
        => repository.Split('#') is [var name, var branch] ? $"/{name}/raw/{branch}/toolbox.json" : $"/{repository}/raw/HEAD/toolbox.json";

    private async Task SendListAsync(HttpContext http, string repository)
    {
        byte[] list;
        lock (_changing)
            list = System.Text.Encoding.UTF8.GetBytes(new JsonObject
            {
                ["format"] = 1, ["name"] = "Testkatalog", ["modules"] = _modules.GetOrAdd(repository, _ => []).DeepClone(),
            }.ToJsonString());
        var etag = $"W/\"{Convert.ToHexStringLower(SHA256.HashData(list))[..16]}\"";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch == etag)
            http.Response.StatusCode = 304;
        else
            await http.Response.Body.WriteAsync(list, http.RequestAborted);
    }

    private async Task AnswerAsync(HttpContext http)
    {
        Requests.Enqueue((http.Request.Path, new HeaderDictionary(http.Request.Headers.ToDictionary())));
        if (http.Request.Path == Address.AbsolutePath)
        {
            http.Response.StatusCode = 302;
            http.Response.Headers.Location = "/liste";
        }
        else if (http.Request.Path == "/liste")
        {
            if (Answer is { } answer)
            {
                await answer(http);
                return;
            }
            await SendListAsync(http, "");
        }
        else if (_modules.Keys.FirstOrDefault(name => name.Length > 0 && http.Request.Path == PathOf(name)) is { } asked)
        {
            http.Response.StatusCode = 302;
            http.Response.Headers.Location = "/roh/" + asked.Replace('#', '/');
        }
        else if (_modules.Keys.FirstOrDefault(name => name.Length > 0 && http.Request.Path == "/roh/" + name.Replace('#', '/')) is { } repository)
        {
            if (RepositoryAnswers.TryGetValue(repository, out var answer))
                await answer(http);
            else
                await SendListAsync(http, repository);
        }
        else if (_files.TryGetValue(http.Request.Path!, out var file))
        {
            if (AnswerPackage is { } answer)
                await answer(http);
            else
                await http.Response.Body.WriteAsync(await File.ReadAllBytesAsync(file, http.RequestAborted), http.RequestAborted);
        }
        else
        {
            http.Response.StatusCode = 404;
        }
    }
}
