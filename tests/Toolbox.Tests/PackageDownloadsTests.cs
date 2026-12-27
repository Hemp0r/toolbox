using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Programme nachladen, von einem echten Server mit https.</summary>
public sealed class PackageDownloadsTests : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly FakeTimeProvider _clock = new();
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly Dictionary<string, RequestDelegate> _answers = [];
    private WebApplication _server = null!;
    private HttpsDownload _http = null!;
    private PackageDownloads _downloads = null!;
    private string _url = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Package => Path.Combine(_temp, "paket");

    private string Program => Path.Combine(Package, "bin", "tool");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Package);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration()
            .ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(CreateCertificate())));
        _server = builder.Build();
        _server.Run(http =>
        {
            _requests.Enqueue(http.Request.Path);
            if (_answers.GetValueOrDefault(http.Request.Path) is { } answer)
                return answer(http);
            http.Response.StatusCode = 404;
            return Task.CompletedTask;
        });
        await _server.StartAsync(Ct);
        _url = _server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()
            .Replace("127.0.0.1", "localhost");
        var handler = HttpsDownload.CreateHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        _http = new HttpsDownload(handler, _clock);
        _downloads = new PackageDownloads(_http);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _server.StopAsync(new CancellationToken(canceled: true));
        await _server.DisposeAsync();
        Directory.Delete(_temp, recursive: true);
    }

    [Theory]
    [InlineData("tool", "tool")]
    [InlineData("tool.zip", "sub/x")]
    [InlineData("tool.tar.gz", "sub/x")]
    public async Task Program_lands_in_its_folder(string file, string expected)
    {
        byte[] content = file switch
        {
            "tool.zip" => Zip(("sub/x", "hallo")),
            "tool.tar.gz" => Tar(new PaxTarEntry(TarEntryType.Directory, "./"), new PaxTarEntry(TarEntryType.Directory, "./sub/"),
                File_("./sub/x", "hallo")),
            _ => "hallo"u8.ToArray(),
        };
        await Add(Offer(file, content));
        Assert.Equal("hallo", await File.ReadAllTextAsync(Path.Combine(Program, expected), Ct));
        Assert.Equal(Hash(content), await File.ReadAllTextAsync(Path.Combine(Program, ".sha256"), Ct));
        if (!OperatingSystem.IsWindows())
            Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(Path.Combine(Program, expected)));
        Assert.Equal(["paket"], Directory.GetFileSystemEntries(_temp).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Only_the_right_architecture_is_loaded()
    {
        var right = Offer("tool", "hallo"u8.ToArray());
        await Add(right, right with { Arch = "arm64", Url = new Uri(_url + "/falsch") });
        Assert.Equal(["/tool"], _requests);
        Assert.Contains("„anderes“ gibt es nicht für amd64", (await Refused(right with { Name = "anderes", Arch = "arm64" })).Message);
    }

    [Theory]
    [InlineData("hash", "Prüfsumme")]
    [InlineData("long", "größer")]
    [InlineData("endless", "größer")]
    [InlineData("short", "kleiner")]
    [InlineData("missing", "404")]
    [InlineData("http", "https")]
    [InlineData("loop", "Weiterleitungen")]
    [InlineData("slow", "10 Minuten")]
    [InlineData("broken", "nicht laden")]
    [InlineData("cut", "brach ab")]
    public async Task Bad_answer_is_refused(string what, string error)
    {
        var good = Offer("tool", "hallo"u8.ToArray());
        var url = $"{_url}/{what}?schluessel=geheim";
        _answers["/hash"] = http => http.Response.WriteAsync("hallO", Ct);
        _answers["/long"] = http => http.Response.WriteAsync("hallo!", Ct);
        _answers["/endless"] = async http =>
        {
            while (!http.RequestAborted.IsCancellationRequested)
                await http.Response.Body.WriteAsync(new byte[1000], http.RequestAborted);
        };
        _answers["/short"] = async http =>
        {
            await http.Response.Body.WriteAsync("hall"u8.ToArray(), Ct);
            await http.Response.Body.FlushAsync(Ct);
        };
        _answers["/http"] = http => Redirect(http, "http://example.com/tool");
        _answers["/loop"] = http => Redirect(http, "/loop");
        _answers["/broken"] = http =>
        {
            http.Abort();
            return Task.CompletedTask;
        };
        _answers["/cut"] = async http =>
        {
            http.Response.ContentLength = 5;
            await http.Response.Body.WriteAsync("ha"u8.ToArray(), Ct);
            await http.Response.Body.FlushAsync(Ct);
            http.Abort();
        };
        _answers["/slow"] = async http =>
        {
            await http.Response.Body.WriteAsync("ha"u8.ToArray(), Ct);
            await http.Response.Body.FlushAsync(Ct);
            _clock.Advance(TimeSpan.FromMinutes(10));
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        };
        var refused = await Refused(good with { Url = new Uri(url) });
        Assert.Contains(error, refused.Message);
        Assert.Contains("tool", refused.Message);
        // In der Adresse kann ein Schlüssel stehen.
        Assert.DoesNotContain("geheim", refused.ToString());
        if (what == "loop")
            Assert.Equal(6, _requests.Count);
    }

    [Fact]
    public async Task Five_redirects_are_followed()
    {
        var good = Offer("tool", "hallo"u8.ToArray());
        for (var i = 1; i < 5; i++)
        {
            var next = $"/r{i + 1}";
            _answers[$"/r{i}"] = http => Redirect(http, next);
        }
        _answers["/r5"] = http => Redirect(http, _url + "/tool");
        await Add(good with { Url = new Uri(_url + "/r1") });
        Assert.Equal("hallo", await File.ReadAllTextAsync(Path.Combine(Program, "tool"), Ct));
    }

    [Theory]
    [InlineData("link")]
    [InlineData("hardlink")]
    [InlineData("device")]
    [InlineData("pipe")]
    [InlineData("outside")]
    [InlineData("absolute")]
    [InlineData("twice")]
    [InlineData("marker")]
    [InlineData("large")]
    [InlineData("many")]
    [InlineData("no-tar")]
    [InlineData("zip-outside")]
    [InlineData("zip-large")]
    [InlineData("zip-many")]
    [InlineData("no-zip")]
    public async Task Dangerous_archive_is_refused(string what)
    {
        var large = new string('0', 100_000);
        byte[] content = what switch
        {
            "link" => Tar(new PaxTarEntry(TarEntryType.SymbolicLink, "x") { LinkName = "/etc/passwd" }),
            "hardlink" => Tar(File_("a", "a"), new PaxTarEntry(TarEntryType.HardLink, "x") { LinkName = "a" }),
            "device" => Tar(new PaxTarEntry(TarEntryType.CharacterDevice, "x") { DeviceMajor = 1, DeviceMinor = 3 }),
            "pipe" => Tar(new PaxTarEntry(TarEntryType.Fifo, "x")),
            "outside" => Tar(File_("../x", "x")),
            "absolute" => Tar(File_("/x", "x")),
            "twice" => Tar(File_("x", "x"), File_("X", "x")),
            "marker" => Tar(File_(".sha256", "x")),
            "large" => Tar(File_("x", large)),
            "many" => Tar([.. Enumerable.Range(0, 12).Select(i => File_($"{i}", "x"))]),
            "zip-outside" => Zip(("../x", "x")),
            "zip-large" => Zip(("x", large)),
            "zip-many" => Zip([.. Enumerable.Range(0, 12).Select(i => ($"{i}", "x"))]),
            _ => "kein Archiv, nur ein etwas längerer Text"u8.ToArray(),
        };
        var file = what.Contains("zip") ? "tool.zip" : "tool.tar.gz";
        var refused = await Assert.ThrowsAsync<PackageException>(() => _downloads.AddAsync(
            Package, [Offer(file, content)], "amd64", new PackageLimits(UnpackedBytes: 50_000, Files: 10), null, Ct));
        Assert.Contains("tool", refused.Message);
        AssertNothingLeft();
        Assert.False(File.Exists(Path.Combine(Package, "bin", "x")));
    }

    [Fact]
    public async Task Long_header_is_refused_before_it_is_read()
    {
        // Mit den üblichen Grenzen, sonst griffe schon die für die Größe.
        var refused = await Refused(Offer("tool.tar.gz", HugeHeader()));
        Assert.Contains("zu lange Angaben", refused.Message);
    }

    [Fact]
    public async Task Limits_count_for_all_programs_together()
    {
        var one = Offer("a.zip", Zip(("x", new string('0', 600))), "eins");
        var two = Offer("b.zip", Zip(("x", new string('0', 600))), "zwei");
        await Assert.ThrowsAsync<PackageException>(() => _downloads.AddAsync(
            Package, [one, two], "amd64", new PackageLimits(UnpackedBytes: 1000), null, Ct));
        await Add(one, two);
        Assert.True(File.Exists(Path.Combine(Package, "bin", "zwei", "x")));
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("TOOL")]
    public async Task Program_of_the_package_is_not_replaced(string name)
    {
        Directory.CreateDirectory(Path.Combine(Package, "bin"));
        await File.WriteAllTextAsync(Path.Combine(Package, "bin", name), "eigenes", Ct);
        await Refused(Offer("tool", "hallo"u8.ToArray()));
        Assert.Equal("eigenes", await File.ReadAllTextAsync(Path.Combine(Package, "bin", name), Ct));
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Unchanged_download_is_not_loaded_again()
    {
        var download = Offer("tool.zip", Zip(("sub/x", "hallo")));
        await Add(download);
        var before = Path.Combine(_temp, "vorher");
        Directory.Move(Package, before);
        Directory.CreateDirectory(Package);

        await _downloads.AddAsync(Package, [download], "amd64", new PackageLimits(), before, Ct);
        Assert.Single(_requests);
        Assert.Equal("hallo", await File.ReadAllTextAsync(Path.Combine(Program, "sub", "x"), Ct));
        if (!OperatingSystem.IsWindows())
            Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(Path.Combine(Program, "sub", "x")));

        // Ein anderes wird geladen, und eine Verknüpfung nie mitkopiert.
        foreach (var next in (ModuleDownload[])[Offer("neu", "neu"u8.ToArray()), download])
        {
            Directory.Delete(Package, recursive: true);
            Directory.CreateDirectory(Package);
            if (next == download)
                File.CreateSymbolicLink(Path.Combine(before, "bin", "tool", "link"), "/etc/passwd");
            await _downloads.AddAsync(Package, [next], "amd64", new PackageLimits(), before, Ct);
            Assert.False(File.Exists(Path.Combine(Program, "link")));
        }
        Assert.Equal(3, _requests.Count);
    }

    [Fact]
    public async Task Cancelling_leaves_nothing()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var download = Offer("tool", "hallo"u8.ToArray());
        _answers["/tool"] = async http =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _downloads.AddAsync(Package, [download], "amd64", new PackageLimits(), null, stop.Token));
        AssertNothingLeft();
    }

    private ModuleDownload Offer(string file, byte[] content, string name = "tool")
    {
        _answers["/" + file] = http => http.Response.Body.WriteAsync(content, Ct).AsTask();
        return new ModuleDownload(name, "amd64", new Uri($"{_url}/{file}"), Hash(content), content.Length);
    }

    private Task Add(params ModuleDownload[] downloads)
        => _downloads.AddAsync(Package, downloads, "amd64", new PackageLimits(), null, Ct);

    private async Task<PackageException> Refused(ModuleDownload download)
    {
        var refused = await Assert.ThrowsAsync<PackageException>(() => Add(download).WaitAsync(TimeSpan.FromSeconds(20), Ct));
        AssertNothingLeft(download.Name);
        return refused;
    }

    private void AssertNothingLeft(string name = "tool")
    {
        Assert.False(Directory.Exists(Path.Combine(Package, "bin", name)) && !File.Exists(Path.Combine(Package, "bin", name)));
        Assert.Equal(["paket"], Directory.GetFileSystemEntries(_temp).Select(Path.GetFileName));
    }

    private static Task Redirect(HttpContext http, string location)
    {
        http.Response.StatusCode = 302;
        http.Response.Headers.Location = location;
        return Task.CompletedTask;
    }

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static PaxTarEntry File_(string name, string content)
        => new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) };

    private static byte[] Tar(params TarEntry[] entries)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            // So beginnt jedes Archiv, das GitHub aus einem Repository baut.
            tar.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = "x" }));
            foreach (var entry in entries)
                tar.WriteEntry(entry);
        }
        return result.ToArray();
    }

    /// <summary>Behauptet, dass vor der ersten Datei 16 MB an Angaben kommen. Das läse .NET ganz in den Speicher.</summary>
    private static byte[] HugeHeader()
    {
        var header = new byte[512];
        "x"u8.CopyTo(header);
        "0000644\0"u8.CopyTo(header.AsSpan(100));
        "00100000000\0"u8.CopyTo(header.AsSpan(124));
        "00000000000\0"u8.CopyTo(header.AsSpan(136));
        header[156] = (byte)'x';
        "ustar\000"u8.CopyTo(header.AsSpan(257));
        header.AsSpan(148, 8).Fill((byte)' ');
        Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(b => b), 8).PadLeft(6, '0') + "\0 ").CopyTo(header.AsSpan(148));
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(header);
            gzip.Write(new byte[10_000]);
        }
        return result.ToArray();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        return result.ToArray();
    }

    internal static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
