using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Desktop.Services;

/// <summary>Ein Auftrag an die laufende App; auf der Befehlszeile nichts, "send" oder "latest".</summary>
public enum AppCommand { Show, Send, Latest }

/// <summary>Sorgt dafür, dass die App nur einmal läuft, und nimmt Aufträge weiterer Starts an.</summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 16;

    // Wer sich verbindet und nichts schickt, soll die anderen nicht aufhalten.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);

    private readonly string _directory;
    private readonly FileStream _lock;

    private SingleInstance(string directory, FileStream @lock) => (_directory, _lock) = (directory, @lock);

    /// <returns>null, wenn die Argumente nicht stimmen.</returns>
    public static AppCommand? ParseArguments(string[] args) => args switch
    {
        [] => AppCommand.Show,
        ["send"] => AppCommand.Send,
        ["latest"] => AppCommand.Latest,
        _ => null,
    };

    /// <summary>
    /// Unter Mac und Linux ein Socket im eigenen Ordner: der Ordner für temporäre Dateien ist nicht in jeder
    /// Umgebung derselbe und unter Linux für alle offen. Windows kennt nur Namen, dort steckt der Ordner darin.
    /// </summary>
    public static string PipeName(string directory) => OperatingSystem.IsWindows()
        ? $"toolbox-desktop-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)), 0, 8)}"
        : Path.Combine(directory, "pipe");

    /// <param name="directory">Der Ordner der App; entsteht hier, nur für den eigenen Benutzer.</param>
    /// <returns>null, wenn die App schon läuft.</returns>
    public static SingleInstance? TryClaim(string directory)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(
                directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            // Die Sperre endet auch bei einem Absturz. Die Pipe allein genügt nicht: unter Mac und Linux
            // nähme ein zweiter Server sie dem ersten einfach weg.
            return new SingleInstance(directory, new FileStream(
                Path.Combine(directory, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <returns>false, wenn die laufende App nicht antwortet.</returns>
    public static async Task<bool> TrySendAsync(string directory, AppCommand command, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(
                    ".", PipeName(directory), PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(deadline.Token);
                await pipe.WriteAsync(Encoding.ASCII.GetBytes($"{command}\n"), deadline.Token);
                // Ohne Bestätigung hat die App die Verbindung nicht mehr bedient, dann noch einmal.
                if (await pipe.ReadAsync(new byte[1], deadline.Token) == 1)
                    return true;
            }
            catch (IOException)
            {
                // Wie ohne Bestätigung.
            }
            catch (Exception ex) when (ex is OperationCanceledException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Läuft bis zum Abbruch. <paramref name="received"/> kommt auf irgendeinem Thread.</summary>
    public async Task ListenAsync(Action<AppCommand> received, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                PipeName(_directory), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ReadTimeout);
                if (await ReadAsync(pipe, timeout.Token) is not { } command)
                    continue;
                await pipe.WriteAsync(new byte[1], timeout.Token);
                received(command);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Abgebrochen, ein fremder Benutzer oder keine Antwort: weiter mit dem Nächsten.
            }
        }
    }

    private static async Task<AppCommand?> ReadAsync(Stream pipe, CancellationToken ct)
    {
        var buffer = new byte[MaxMessageBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await pipe.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0)
                return null;
            length += read;
            if (buffer[length - 1] != '\n')
                continue;
            var message = Encoding.ASCII.GetString(buffer, 0, length - 1);
            return Enum.GetValues<AppCommand>().Where(c => c.ToString() == message).Cast<AppCommand?>().FirstOrDefault();
        }
        return null;
    }

    public void Dispose() => _lock.Dispose();
}
