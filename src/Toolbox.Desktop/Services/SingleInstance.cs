using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Desktop.Services;

/// <summary>Ein Auftrag an die laufende App; auf der Befehlszeile nichts, "send" oder "latest".</summary>
public enum AppCommand { Show, Send, Latest }

/// <summary>Was aus einem Auftrag wurde.</summary>
public enum HandOver
{
    Accepted,

    /// <summary>Die App ist gestartet, wartet aber noch auf einen Bildschirm.</summary>
    NoDisplay,

    /// <summary>Die laufende App antwortet nicht.</summary>
    NoAnswer,
}

/// <summary>Sorgt dafür, dass die App nur einmal läuft, und nimmt Aufträge weiterer Starts an.</summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 16;

    // Die Antwort auf einen Auftrag.
    private const byte Accepted = 0, NoDisplay = 1;

    // Wer sich verbindet und nichts schickt, soll die anderen nicht aufhalten.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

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
    /// <exception cref="IOException">Der Ordner ist nicht benutzbar.</exception>
    public static SingleInstance? TryClaim(string directory)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(directory);
            else
                Directory.CreateDirectory(
                    directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // Die Sperre endet auch bei einem Absturz. Die Pipe allein genügt nicht: unter Mac und Linux
            // nähme ein zweiter Server sie dem ersten einfach weg.
            return new SingleInstance(directory, new FileStream(
                Path.Combine(directory, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException ex) when (IsLocked(ex))
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    // .NET unterscheidet das nur über die Nummer des Systems.
    private static bool IsLocked(IOException ex)
        => OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
            : ex.HResult == (OperatingSystem.IsMacOS() ? 35 : 11); // EWOULDBLOCK

    public static async Task<HandOver> TrySendAsync(string directory, AppCommand command, TimeSpan timeout)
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
                var answer = new byte[1];
                if (await pipe.ReadAsync(answer, deadline.Token) == 1)
                    return answer[0] == Accepted ? HandOver.Accepted : HandOver.NoDisplay;
            }
            catch (IOException)
            {
                // Wie ohne Bestätigung.
            }
            catch (Exception ex) when (
                ex is OperationCanceledException or UnauthorizedAccessException or ArgumentException)
            {
                // Das letzte: der Pfad ist zu lang für einen Socket.
                return HandOver.NoAnswer;
            }
        }
    }

    /// <summary>Läuft bis zum Abbruch. Beide Rückrufe kommen auf irgendeinem Thread.</summary>
    /// <param name="received">null, solange ein Bildschirm fehlt; dann bekommen alle eine Absage.</param>
    /// <param name="failed">Es kommen keine Aufträge an, auch beim zweiten Versuch nicht. Einmal je Ausfall; versucht wird weiter.</param>
    public async Task ListenAsync(Action<AppCommand>? received, Action<Exception> failed, CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Eine Pipe für alle nacheinander. Unter Windows wäre ihr Name sonst zwischendurch frei, und
                // solange die alte noch zugeht, ließe sich keine neue anlegen.
                await using var pipe = new NamedPipeServerStream(
                    PipeName(_directory), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                while (true)
                {
                    await pipe.WaitForConnectionAsync(ct);
                    failures = 0;
                    await ServeAsync(pipe, received, ct);
                    pipe.Disconnect();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Ein einzelner Fehler ist oft nur ein Aufrufer, der sofort wieder aufgelegt hat.
                if (++failures == 2)
                    failed(ex);
                await Task.Delay(RetryDelay, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    private static async Task ServeAsync(
        NamedPipeServerStream pipe, Action<AppCommand>? received, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            if (await ReadAsync(pipe, timeout.Token) is not { } command)
                return;
            await pipe.WriteAsync(new[] { received is null ? NoDisplay : Accepted }, timeout.Token);
            received?.Invoke(command);
            // Trennen verwirft unter Windows, was noch unterwegs ist. Die Gegenseite legt auf, sobald sie die
            // Bestätigung hat.
            await pipe.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Die Gegenseite ist weg oder schickt nichts: weiter mit dem Nächsten.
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
