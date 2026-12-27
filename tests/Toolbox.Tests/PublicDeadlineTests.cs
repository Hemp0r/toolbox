using System.Net;
using System.Net.Sockets;

namespace Toolbox.Tests;

/// <summary>Eine eigene Klasse, denn die Frist läuft hier wirklich ab: Nur der echte Kestrel schreibt dabei etwas ins Log.</summary>
public sealed class PublicDeadlineTests : IDisposable
{
    private readonly string _modules = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private readonly string _sockets = ShortTemp.Create();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_modules, recursive: true);
        Directory.Delete(_sockets, recursive: true);
    }

    /// <summary>Sonst könnte jeder das Log mit Fehlern füllen, die keine der Toolbox sind.</summary>
    [Fact]
    public async Task A_body_that_never_ends_leaves_no_error_in_the_log()
    {
        TestPackages.Install(_modules, "probe", manifest: json => PublicPackage.Set(json, "POST /s/{key} 100000"), complete: true);
        var (normal, open) = (RunningHost.FreePort(), RunningHost.FreePort());
        await using var host = await RunningHost.StartAsync(normal, "http_ports",
            $"--Share:Port={open}", $"--Share:Url={ToolboxFactory.ShareUrl}", $"--Modules:Directory={_modules}",
            $"--Modules:TempDirectory={_sockets}", "--Modules:Catalog=false", $"--Modules:Paths:0={_modules}/keine");
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, open, Ct);
        var stream = tcp.GetStream();

        // So viel auf einmal, dass der Durchschnitt für Kestrel reicht. Sonst trennt es vor uns, und dabei entsteht der Fehler nicht.
        await stream.WriteAsync("POST /s/abc HTTP/1.1\r\nHost: x\r\nContent-Length: 100000\r\n\r\n"u8.ToArray(), Ct);
        await stream.WriteAsync(new byte[99_000], Ct);
        var status = await new StreamReader(stream).ReadLineAsync(Ct);

        Assert.StartsWith("HTTP/1.1 408 ", status);
        // Das Log kommt mit Verzögerung an, nach dem Beenden ist es vollständig.
        await host.StopAsync();
        Assert.DoesNotContain(host.Log, line => line.Contains("\"Error\"") || line.Contains("Critical"));
    }
}
