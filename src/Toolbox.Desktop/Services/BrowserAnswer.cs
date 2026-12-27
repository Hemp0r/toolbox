using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace Toolbox.Desktop.Services;

/// <summary>
/// Lauscht auf 127.0.0.1, bis der Browser den Einmalcode bringt, und zeigt dort danach, wie es ausging.
/// Lauscht, bis es verworfen wird.
/// </summary>
public sealed class BrowserAnswer : IDisposable
{
    private const string ResultPath = "/ergebnis";

    // Cookies anderer Dienste auf 127.0.0.1 schickt der Browser mit, auch viele.
    private const int MaxRequestBytes = 64 * 1024;

    private const string Style = "body{margin:0;padding:48px 24px;background:#EDF1EF;color:#15211F;"
        + "font:16px/1.45 system-ui,sans-serif}main{max-width:480px;margin:auto;overflow-wrap:anywhere}h1{font-size:24px}";

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(3);

    private static readonly string PageHeaders =
        $"Content-Security-Policy: default-src 'none'; style-src 'sha256-{Hash(Style)}'; frame-ancestors 'none'\r\n"
        + "Content-Type: text/html; charset=utf-8\r\n";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly CancellationTokenSource _stopped = new();
    private readonly string _state = Secret();
    private readonly TaskCompletionSource<string> _code = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <exception cref="SocketException">Das System gibt keinen Port her.</exception>
    public BrowserAnswer()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    /// <summary>Beweist beim Abholen des Tokens, dass der Code für diese App ist (PKCE). Verlässt sie erst dann.</summary>
    public string Verifier { get; } = Secret();

    /// <summary>Die Seite, auf der man das Verbinden bestätigt.</summary>
    public Uri ConfirmAddress(Uri toolbox, string name) => new(toolbox,
        $"/connect?port={((IPEndPoint)_listener.LocalEndpoint).Port}&state={_state}"
        + $"&challenge={Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)))}"
        + $"&name={Uri.EscapeDataString(name)}");

    /// <summary>Der Code aus der ersten Antwort mit dem richtigen "state"; alle anderen zählen nicht.</summary>
    /// <exception cref="SocketException">Das Lauschen ist gescheitert.</exception>
    public Task<string> CodeAsync(CancellationToken ct) => _code.Task.WaitAsync(ct);

    /// <summary>Zeigt das Ergebnis im Browser. Wartet nur kurz, falls der gar nicht danach fragt.</summary>
    /// <param name="error">Warum es nicht geklappt hat; null, wenn die App verbunden ist.</param>
    /// <param name="account">Mit wessen Konto die App dann verbunden ist.</param>
    public async Task ShowAsync(string? error, string? account)
    {
        _result.SetResult(error is null
            ? Page(T($"Connected, you can close this window"),
                T($"Connected as <bdi>{WebUtility.HtmlEncode(account)}</bdi>. If this is not your account, sign in again in the desktop app under “Settings”."))
            : Page(T($"Not connected"), WebUtility.HtmlEncode(error)));
        await Task.WhenAny(_shown.Task, Task.Delay(ShowTimeout));
    }

    public void Dispose()
    {
        _stopped.Cancel();
        _listener.Dispose();
    }

    private static string Secret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                // Nicht nacheinander: Browser öffnen auch Verbindungen, auf denen sie nichts schicken.
                _ = AnswerAsync(await _listener.AcceptTcpClientAsync(_stopped.Token).ConfigureAwait(false));
        }
        catch (SocketException ex) when (!_stopped.IsCancellationRequested)
        {
            _code.TrySetException(ex);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Das Warten ist vorbei.
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                if (await ReadTargetAsync(stream).ConfigureAwait(false) is not { } target)
                    return;
                var (answer, isResult) = await RespondAsync(target).ConfigureAwait(false);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(answer), _stopped.Token).ConfigureAwait(false);
                if (isResult)
                    _shown.TrySetResult();
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // Der Browser hat aufgelegt oder schickt nichts.
        }
    }

    /// <returns>Pfad und Query einer GET-Anfrage; null, wenn es keine ist.</returns>
    private async Task<Uri?> ReadTargetAsync(NetworkStream stream)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopped.Token);
        timeout.CancelAfter(ReadTimeout);
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        // Bis zum Ende der Kopfzeilen: bliebe etwas ungelesen, käme die Antwort womöglich nicht an.
        while (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token).ConfigureAwait(false);
            if (read == 0)
                return null;
            length += read;
        }

        var line = Encoding.ASCII.GetString(buffer, 0, buffer.AsSpan().IndexOf("\r\n"u8));
        return line.Split(' ') is ["GET", ['/', ..] target, _]
            && Uri.TryCreate($"http://127.0.0.1{target}", UriKind.Absolute, out var uri)
                ? uri
                : null;
    }

    private async Task<(string Answer, bool IsResult)> RespondAsync(Uri target)
    {
        if (target.AbsolutePath == "/")
        {
            var query = HttpUtility.ParseQueryString(target.Query);
            if (IsState(query["state"]) && query["code"] is { Length: > 0 } code && _code.TrySetResult(code))
                // Eine Weiterleitung, damit der Code weder in der Adresszeile noch im Verlauf bleibt.
                return (Http("303 See Other", $"Location: {ResultPath}\r\n", ""), false);
        }
        else if (target.AbsolutePath == ResultPath && _code.Task.IsCompletedSuccessfully)
        {
            return (await _result.Task.WaitAsync(_stopped.Token).ConfigureAwait(false), true);
        }
        return (Http("404 Not Found", "", ""), false);
    }

    private bool IsState(string? state) => CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(state ?? ""), Encoding.UTF8.GetBytes(_state));

    /// <param name="html">Fremder Text darin muss schon kodiert sein.</param>
    private static string Page(string title, string html) => Http("200 OK", PageHeaders,
        $"<!DOCTYPE html><html lang=\"{CultureInfo.CurrentUICulture.Name}\"><head><meta charset=\"utf-8\"><title>{title} – Toolbox</title>"
        + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
        + $"<style>{Style}</style></head><body><main><h1>{title}</h1><p>{html}</p></main></body></html>");

    private static string Http(string status, string headers, string body)
        => $"HTTP/1.1 {status}\r\n{headers}Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n"
            + $"X-Content-Type-Options: nosniff\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n"
            + $"Connection: close\r\n\r\n{body}";
}
