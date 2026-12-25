using System.Net.Sockets;
using System.Text;
using Toolbox.Abstractions;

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

    internal RunningModule Run { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
            _release(this);
    }
}

/// <summary>Ein gestarteter Prozess und die Verbindung zu ihm.</summary>
internal sealed class RunningModule(IModuleProcess process, string socket, string secret) : IDisposable
{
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
            // Wie Kestrel sie liest. Ohne das scheiterte jede Anfrage mit einem Umlaut in einer Kopfzeile.
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ConnectCallback = async (_, ct) =>
            {
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct);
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
