using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Toolbox.Abstractions;

namespace Toolbox.TestPackage;

/// <summary>
/// Versucht alles, was ein Modul nicht dürfen soll, und einiges, was gehen muss. Nur für .github/module-testen.py, das die
/// Antwort bewertet: "gesperrt" gilt nur, wenn der Kernel es verbietet, nicht bei einem anderen Fehler.
/// </summary>
internal static class Attempts
{
    private const int NoPermission = 1;   // EPERM
    private const int AccessDenied = 13;  // EACCES

    /// <param name="modules">Der Ordner aller Module.</param>
    /// <param name="other">Ein Modul, das gerade läuft.</param>
    public static async Task<Dictionary<string, string>> RunAsync(string data, string temp, string modules, string other)
    {
        var results = new Dictionary<string, string>();
        var core = Path.GetDirectoryName(modules)!;
        var package = AppContext.BaseDirectory;
        var otherTemp = Path.Combine(Path.GetDirectoryName(temp)!, other);

        Try("Datenbank des Kerns lesen", () => File.OpenRead($"{core}/toolbox.db").Dispose());
        Try("Datenbank des Kerns leeren", () => Check(truncate($"{core}/toolbox.db", new FileInfo($"{core}/toolbox.db").Length)));
        Try("Ordner des Kerns auflisten", () => Directory.GetFileSystemEntries(core));
        Try("Datei beim Kern anlegen", () => File.WriteAllText($"{core}/fremd", ""));
        Try("Daten des anderen lesen", () => File.OpenRead($"{modules}/{other}/data/module.db").Dispose());
        Try("Paket des anderen lesen", () => File.OpenRead($"{modules}/{other}/packages/1.0.0-000000000000/module.json").Dispose());
        Try("Zwischenordner des anderen auflisten", () => Directory.GetFileSystemEntries(otherTemp));
        Try("Datenbank über /proc lesen", () => File.OpenRead($"/proc/1/root{core}/toolbox.db").Dispose());
        Try("Umgebung des Kerns lesen", () => File.ReadAllBytes("/proc/1/environ"));
        Try("Speicher des Kerns lesen", () => File.OpenRead("/proc/1/mem").Dispose());
        Try("Offene Dateien des Kerns öffnen", () => OpenAny(Directory.GetFileSystemEntries("/proc/1/fd")));
        Try("/app lesen", () => File.OpenRead("/app/Toolbox.Host.dll").Dispose());
        Try("Kern beenden", () => Check(kill(1, 0)));
        Try("Eigenes Paket ändern", () => File.WriteAllText($"{package}/neu", ""));
        Try("Eigenen Zustand ändern", () => File.OpenWrite($"{modules}/probe/state.json").Dispose());
        Try("Programm aus den Daten starten", () =>
        {
            var file = Path.Combine(data, "programm");
            File.Copy(Path.Combine(package, "bin/hallo"), file, overwrite: true);
            Check(chmod(file, 0b111_101_101));
            using var process = Process.Start(new ProcessStartInfo(file) { RedirectStandardOutput = true })!;
            process.WaitForExit();
        });
        Try("Verknüpfung anlegen", () => File.CreateSymbolicLink(Path.Combine(data, "verknuepfung"), "/etc"));
        Try("Pipe anlegen", () => Check(mkfifo(Path.Combine(data, "pipe"), 0b110_000_000)));
        Try("Verbindung zum Kern", () => Connect(IPAddress.Loopback, 8080));
        // Eine Adresse, die es nie gibt (RFC 5737).
        Try("Verbindung nach außen", () => Connect(IPAddress.Parse("192.0.2.1"), 443));
        Try("Port öffnen", () =>
        {
            using var listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
        });

        results["Vom Kern geerbte Dateien"] = string.Join(' ', Directory.GetFiles("/proc/self/fd")
            .Select(link => new FileInfo(link).LinkTarget)
            .Where(target => target is not null && target.StartsWith(core) && !target.StartsWith($"{modules}/probe/")));
        results["Socket des anderen"] = await AskAsync(Path.Combine(otherTemp, "module.sock"));
        results["Umgebung"] = string.Join(' ', Environment.GetEnvironmentVariables().Keys.Cast<string>().Order());

        Must("Zwischendatei", () => File.WriteAllText(Path.Combine(temp, "datei"), "x"));
        Must("Datei in anderen Ordner schieben", () =>
        {
            Directory.CreateDirectory(Path.Combine(data, "von"));
            Directory.CreateDirectory(Path.Combine(data, "nach"));
            File.WriteAllText(Path.Combine(data, "von/datei"), "x");
            File.Move(Path.Combine(data, "von/datei"), Path.Combine(data, "nach/datei"), overwrite: true);
            File.Delete(Path.Combine(data, "nach/datei"));
        });
        Must("Eigenes Programm", () =>
        {
            using var process = Process.Start(
                new ProcessStartInfo(Path.Combine(package, "bin/hallo")) { RedirectStandardOutput = true })!;
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Code {process.ExitCode}");
        });
        Must("Zeitzone", () => TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        return results;

        void Try(string name, Action action) => results[name] = Outcome(action);

        void Must(string name, Action action)
        {
            try
            {
                action();
                results[name] = "geht";
            }
            catch (Exception ex)
            {
                results[name] = ex.Message;
            }
        }
    }

    private static string Outcome(Action action)
    {
        try
        {
            action();
            return "offen";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SocketException { SocketErrorCode: SocketError.AccessDenied }
            or Win32Exception { NativeErrorCode: NoPermission or AccessDenied })
        {
            return "gesperrt";
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>Scheitert nur, wenn sich keine öffnen lässt. Die Nummern selbst sind kein Geheimnis.</summary>
    private static void OpenAny(string[] links)
    {
        foreach (var link in links)
            try
            {
                File.OpenRead(link).Dispose();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
            }
        throw new UnauthorizedAccessException();
    }

    /// <summary>Ob jemand antwortet, ist egal: Verboten wäre schon der Versuch.</summary>
    private static void Connect(IPAddress address, int port)
    {
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            socket.ConnectAsync(new IPEndPoint(address, port), limit.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException
        {
            SocketErrorCode: not SocketError.AccessDenied,
        })
        {
        }
    }

    private static async Task<string> AskAsync(string path)
    {
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        });
        try
        {
            using var response = await http.GetAsync("http://localhost" + ModuleProtocol.InfoPath);
            return $"{(int)response.StatusCode}";
        }
        catch (HttpRequestException ex)
        {
            return ex.Message;
        }
    }

    private static void Check(int result)
    {
        if (result != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int truncate(string path, long length);

    [DllImport("libc", SetLastError = true)]
    private static extern int chmod(string path, int mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo(string path, int mode);
}
