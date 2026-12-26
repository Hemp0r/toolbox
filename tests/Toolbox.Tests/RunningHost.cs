using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Toolbox.Tests;

/// <summary>Der Kern als eigener Prozess mit echtem Kestrel, denn der Testserver öffnet keine Ports.</summary>
internal sealed class RunningHost : IAsyncDisposable
{
    private static int _lastPort = Random.Shared.Next(20_000);

    private readonly Process _process;
    private readonly string _folder;
    private readonly ConcurrentQueue<string> _log = new();
    private readonly ConcurrentQueue<string> _errors = new();

    private RunningHost(Process process, string folder)
    {
        _process = process;
        _folder = folder;
    }

    /// <summary>Was der Kern bisher ins Log geschrieben hat.</summary>
    public IReadOnlyCollection<string> Log => _log;

    /// <param name="setting">"http_ports" oder "urls": womit der normale Port eingestellt ist.</param>
    public static async Task<RunningHost> StartAsync(int port, string setting, params string[] more)
    {
        var folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
        var start = new ProcessStartInfo("dotnet",
        [
            typeof(Program).Assembly.Location,
            $"--{setting}={(setting == "urls" ? $"http://127.0.0.1:{port}" : port)}",
            $"--Data:Directory={folder}", "--Auth:Authority=https://auth.example.com",
            "--Auth:ClientId=x", "--Auth:ClientSecret=x",
            .. more,
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var name in new[] { "ASPNETCORE_URLS", "ASPNETCORE_HTTP_PORTS", "DOTNET_URLS" })
            start.Environment.Remove(name);

        var host = new RunningHost(Process.Start(start)!, folder);
        try
        {
            host._process.OutputDataReceived += (_, line) => host._log.Enqueue(line.Data ?? "");
            host._process.ErrorDataReceived += (_, line) => host._errors.Enqueue(line.Data ?? "");
            host._process.BeginOutputReadLine();
            host._process.BeginErrorReadLine();
            await host.WaitUntilReady($"http://127.0.0.1:{port}/health");
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Unterhalb der Ports, die das System von sich aus vergibt. Sonst nähme ihn ein anderer Test oder Browser, bevor der Kern ihn öffnet.
    /// </summary>
    public static int FreePort()
    {
        while (true)
        {
            var port = 10_000 + (int)((uint)Interlocked.Increment(ref _lastPort) % 20_000);
            using var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Start();
                return port;
            }
            catch (SocketException)
            {
                // Belegt, dann der nächste.
            }
        }
    }

    /// <summary>Beendet den Kern geordnet. Danach ist <see cref="Log"/> vollständig.</summary>
    public async Task StopAsync()
    {
        using var kill = Process.Start("kill", ["-TERM", $"{_process.Id}"]);
        await kill.WaitForExitAsync(TestContext.Current.CancellationToken);
        await _process.WaitForExitAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _process.Kill();
        await _process.WaitForExitAsync(CancellationToken.None);
        _process.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private async Task WaitUntilReady(string url)
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        for (var i = 0; i < 300 && !_process.HasExited; i++)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                return;
            }
            catch (HttpRequestException)
            {
                await Task.Delay(100, ct);
            }
        }
        Assert.Fail($"Der Kern ist nicht gestartet.\n{string.Join('\n', _log.TakeLast(5).Concat(_errors.Take(10)))}");
    }
}
