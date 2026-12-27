using System.Net.Sockets;
using System.Text;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>Hält ein laufendes Modul wach, bis der Aufrufer fertig ist.</summary>
public sealed class ModuleLease : IDisposable
{
    private readonly Action<ModuleLease> _release;
    private int _released;

    internal ModuleLease(RunningModule run, Action<ModuleLease> release)
    {
        Run = run;
        _release = release;
    }

    /// <summary>Führt zum Socket des Moduls und schickt das Geheimnis mit.</summary>
    public HttpMessageInvoker Http => Run.Http;

    /// <summary>Die Version, die läuft. Wer auf ein Update gewartet hat, kennt vielleicht noch die davor.</summary>
    public InstalledModule Module => Run.Module;

    /// <summary>Der Kern beendet das Modul, obwohl noch jemand damit arbeitet.</summary>
    public CancellationToken Ending => Run.Ending;

    /// <summary>Warum, für den Nutzer; null, solange es läuft oder von selbst endete.</summary>
    public RejectedException? Refusal => Run.Refusal;

    internal RunningModule Run { get; }

    /// <summary>
    /// Nach einem Abbruch durch das Modul, bevor der Aufrufer davon erfährt. Stirbt ein Prozess, reißt zuerst die Verbindung,
    /// und erst danach gilt er als beendet. Wer gleich noch einmal fragt, träfe sonst wieder den toten.
    /// </summary>
    public async Task WaitForEndAsync(CancellationToken ct)
    {
        // Höchstens kurz und nach der echten Uhr: Vielleicht lebt das Modul und hat nur diese eine Anfrage abgebrochen.
        try
        {
            await Run.Process.Exited.WaitAsync(TimeSpan.FromSeconds(2), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
            _release(this);
    }
}

/// <summary>Ein gestarteter Prozess und die Verbindung zu ihm.</summary>
internal sealed class RunningModule(IModuleProcess process, InstalledModule module, string secret) : IDisposable
{
    public InstalledModule Module => module;

    public IModuleProcess Process => process;

    public HttpMessageInvoker Http { get; } = new(new SecretHandler(secret)
    {
        InnerHandler = new SocketsHttpHandler
        {
            // Der Kern reicht nur durch: Alles, was der Client selbst täte, stünde dabei im Weg.
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            // Sonst läse .NET nach einem Abbruch noch bis zu 2 Sekunden weiter, und erst dann erführe das Modul davon. So lange hat es
            // aber nur Zeit, um eine schwere Aufgabe zu beenden. Der Preis ist manchmal eine neue Verbindung.
            ResponseDrainTimeout = TimeSpan.Zero,
            // Wie Kestrel sie liest. Ohne das scheiterte jede Anfrage mit einem Umlaut in einer Kopfzeile.
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ConnectCallback = async (_, ct) =>
            {
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await connection.ConnectAsync(new UnixDomainSocketEndPoint(module.Socket), ct);
                    return new NetworkStream(connection, ownsSocket: true);
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            },
        },
    });

    /// <summary>Wie viele Aufrufer gerade damit arbeiten.</summary>
    public int Users { get; set; }

    /// <summary>Wie viele es insgesamt schon waren.</summary>
    public int Uses { get; set; }

    public ITimer? Idle { get; set; }

    /// <summary>Erledigt, sobald niemand mehr damit arbeitet. Gesetzt, wenn jemand darauf wartet.</summary>
    public TaskCompletionSource? Unused { get; set; }

    /// <summary>Erledigt, sobald der Prozess und seine Zwischendateien weg sind. Vorher darf kein neuer beginnen. Scheitert nie.</summary>
    public Task CleanedUp { get; set; } = Task.CompletedTask;

    private readonly CancellationTokenSource _ending = new();

    public CancellationToken Ending => _ending.Token;

    public RejectedException? Refusal { get; private set; }

    /// <summary>Bricht ab, was noch läuft. Nie innerhalb der Sperre, denn hier laufen fremde Fortsetzungen.</summary>
    public Task RefuseAsync(RejectedException reason)
    {
        Refusal = reason;
        return _ending.CancelAsync();
    }

    public void Dispose()
    {
        Idle?.Dispose();
        Http.Dispose();
    }

    private sealed class SecretHandler(string secret) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.Headers.Add(ModuleProtocol.Secret, secret);
            return base.SendAsync(request, ct);
        }
    }
}
