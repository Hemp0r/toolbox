using System.Net;
using System.Net.NetworkInformation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Keine Quelle schickt die Toolbox ins Heimnetz. Der Server im Test zählt, was wirklich bei ihm ankommt.</summary>
public sealed class HomeNetworkTests : IAsyncLifetime
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly FakeInternet _internet = new();
    private FakeCatalog _home = null!;
    private FakeCatalog _foreign = null!;
    private HttpsDownload _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ein Server im Internet, unter diesem Namen auch im Zertifikat egal.</summary>
    private Uri Foreign => _internet.Host("git.example.com", _foreign);

    public async ValueTask InitializeAsync()
    {
        _home = await FakeCatalog.StartAsync();
        _foreign = await FakeCatalog.StartAsync();
        _http = FakeCatalog.CreateDownload(_clock, _internet);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _home.DisposeAsync();
        await _foreign.DisposeAsync();
        Directory.Delete(_temp, recursive: true);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.178.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("198.18.0.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("140.82.121.3", false)]
    [InlineData("::", true)]
    [InlineData("::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("2606:50c0:8000::153", false)]
    // In IPv6 verpacktes IPv4.
    [InlineData("::ffff:192.168.1.1", true)]
    [InlineData("::ffff:140.82.121.3", false)]
    [InlineData("::192.168.1.1", true)]
    [InlineData("64:ff9b::192.168.1.1", true)]
    [InlineData("64:ff9b::140.82.121.3", false)]
    [InlineData("64:ff9b:1::8.8.8.8", true)]
    [InlineData("2002:c0a8:0101::1", true)]
    [InlineData("2002:8c52:7903::1", false)]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2", true)]
    public void Address_belongs_home(string address, bool home) => Assert.Equal(home, HomeNetwork.Contains(IPAddress.Parse(address)));

    [Fact]
    public void Own_addresses_belong_home()
        => Assert.All(
            NetworkInterface.GetAllNetworkInterfaces().SelectMany(network => network.GetIPProperties().UnicastAddresses),
            own => Assert.True(HomeNetwork.Contains(own.Address), own.Address.ToString()));

    [Fact]
    public async Task Redirect_into_the_home_network_is_refused()
    {
        _foreign.Answer = http => Redirect(http, _home.Address);
        await Refused(Foreign, NetworkReach.Internet, "localhost");
        await Refused(Foreign, NetworkReach.InternetAnd(Foreign), "localhost");
        // Auch ohne Namen, und das Ziel nennt nur Host und Port.
        _foreign.Answer = http => Redirect(http, new Uri($"https://127.0.0.1:{_home.Address.Port}/geheim"));
        await Refused(Foreign, NetworkReach.Internet, "127.0.0.1");
        Assert.Empty(_home.Requests);
        Assert.Equal(0, _home.Connections);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task Name_that_points_home_is_refused(string address)
    {
        var url = _internet.Host("getarnt.example.com", _home, IPAddress.Parse(address));
        await Refused(url, NetworkReach.Internet, "getarnt.example.com");
        Assert.Equal(0, _home.Connections);
    }

    /// <summary>Verbunden wird mit der geprüften IP. Ein zweites Nachschlagen könnte etwas anderes ergeben.</summary>
    [Fact]
    public async Task Name_is_looked_up_once()
    {
        await Read(Foreign, NetworkReach.Internet);
        Assert.Equal((1, 1), (_internet.Lookups("git.example.com"), _foreign.Connections));
    }

    /// <summary>Wie im Betrieb, ohne nachgestellte Namen.</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public async Task Handler_of_the_server_stays_out(string host)
    {
        using var http = new HttpsDownload(HttpsDownload.CreateHandler(mayGoHome: true), HttpsDownload.CreateHandler(mayGoHome: false), _clock);
        var url = new UriBuilder(_home.Address) { Host = host }.Uri;
        var refused = await Assert.ThrowsAsync<PackageException>(
            () => http.ReadAsync("toolbox.json", url, null, 1, TimeSpan.FromSeconds(20), NetworkReach.Internet, Ct));
        Assert.Equal(url, refused.AtHome);
        Assert.Equal(0, _home.Connections);
    }

    [Fact]
    public async Task Own_server_at_home_is_reached()
    {
        await Refused(_home.Address, NetworkReach.Internet, "localhost");
        Assert.NotNull(await Read(_home.Address, NetworkReach.InternetAnd(_home.Address)));
    }

    [Fact]
    public async Task Own_server_does_not_open_the_rest_of_the_home_network()
    {
        var other = await FakeCatalog.StartAsync();
        await using (other)
        {
            _home.Answer = http => Redirect(http, other.Address);
            await Refused(_home.Address, NetworkReach.InternetAnd(_home.Address), $"localhost:{other.Address.Port}");
            Assert.Equal(0, other.Connections);
        }
    }

    [Fact]
    public async Task Open_connection_of_another_source_is_not_shared()
    {
        await Read(_home.Address, NetworkReach.InternetAnd(_home.Address));
        var before = _home.Requests.Count;
        _foreign.Answer = http => Redirect(http, _home.Address);
        await Refused(Foreign, NetworkReach.Internet, "localhost");
        Assert.Equal(before, _home.Requests.Count);
    }

    [Fact]
    public async Task Downloads_of_a_module_stay_out_of_the_home_network()
    {
        var package = Directory.CreateDirectory(Path.Combine(_temp, "paket")).FullName;
        var download = new ModuleDownload("tool", "amd64", "linux", _home.Address, new string('a', 64), 5);
        var downloads = new PackageDownloads(_http);
        var refused = await Assert.ThrowsAsync<PackageException>(
            () => downloads.AddAsync(package, [download], "amd64", new PackageLimits(), null, NetworkReach.Internet, Ct));
        Assert.Contains("Heimnetz", refused.Message);
        Assert.Equal(0, _home.Connections);
        // Wie bisher: Was ein Admin selbst hochlädt, darf auch vom eigenen Server laden.
        refused = await Assert.ThrowsAsync<PackageException>(
            () => downloads.AddAsync(package, [download], "amd64", new PackageLimits(), null, NetworkReach.Anywhere, Ct));
        Assert.DoesNotContain("Heimnetz", refused.Message);
        Assert.NotEqual(0, _home.Connections);
    }

    private Task<HttpsDownload.TextAnswer?> Read(Uri url, NetworkReach reach)
        => _http.ReadAsync("toolbox.json", url, null, 1 << 20, TimeSpan.FromSeconds(20), reach, Ct);

    private async Task Refused(Uri url, NetworkReach reach, string host)
    {
        var refused = await Assert.ThrowsAsync<PackageException>(() => Read(url, reach));
        Assert.Contains($"{host} liegt im Heimnetz", refused.Message.Replace($":{_home.Address.Port}", ""));
        Assert.DoesNotContain("geheim", refused.Message);
        Assert.NotNull(refused.AtHome);
    }

    private static Task Redirect(HttpContext http, Uri to)
    {
        http.Response.StatusCode = 302;
        http.Response.Headers.Location = to.ToString();
        return Task.CompletedTask;
    }
}
