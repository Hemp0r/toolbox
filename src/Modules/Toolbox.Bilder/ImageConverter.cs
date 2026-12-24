using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Toolbox.Abstractions;

namespace Toolbox.Bilder;

/// <summary>
/// Lässt jedes Bild von einem eigenen Prozess umwandeln (<see cref="Worker"/>). Große Fotos brauchen mehrere hundert
/// MB, und fremde Dateien laufen durch Bibliotheken in C: Geht dort der Speicher aus, stürzt etwas ab oder hängt,
/// trifft es nur dieses Bild und nicht die Toolbox. Gespeichert wird nichts.
/// </summary>
internal sealed class ImageConverter(ILogger<ImageConverter> logger) : IDisposable
{
    public const int MaxBytes = 30_000_000;
    public const int MaxPixels = 50_000_000;

    // Cloudflare wartet nur 100 Sekunden auf den Anfang der Antwort.
    private static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(90);

    // Der Container hat 768 MB, das reicht nur für ein großes Bild zugleich.
    private readonly SemaphoreSlim _turn = new(1);

    public void Dispose() => _turn.Dispose();

    public async Task ConvertAsync(HttpContext http, string? to, bool stripMetadata, CancellationToken ct)
    {
        var output = ImageFormats.FindOutput(to) ?? throw new RejectedException(
            $"Das Zielformat fehlt oder ist unbekannt. Möglich sind: {string.Join(", ", ImageFormats.OutputNames)}.",
            field: "to");
        var length = http.Request.ContentLength ?? 0;
        if (length > MaxBytes)
            throw TooLarge();

        await _turn.WaitAsync(ct);
        DirectoryInfo? folder = null;
        try
        {
            // ImageMagick legt HEIC-Dateien zum Lesen hier ab. Bricht der Prozess ab, räumt er sie nicht selbst weg.
            folder = Directory.CreateTempSubdirectory("toolbox-bild-");
            using var process = Start(output.Name, stripMetadata, length, folder.FullName);
            try
            {
                await RunAsync(process, http, output.MediaType, ct);
            }
            finally
            {
                // Erst wenn er wirklich weg ist, ist sein Speicher für das nächste Bild frei.
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        finally
        {
            try
            {
                folder?.Delete(recursive: true);
            }
            finally
            {
                _turn.Release();
            }
        }
    }

    private async Task RunAsync(Process process, HttpContext http, string mediaType, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxDuration);
        var result = process.StandardOutput.BaseStream;
        var first = new byte[1];
        try
        {
            await SendAsync(http.Request.Body, process.StandardInput.BaseStream, limit.Token);
            if (await result.ReadAsync(first, limit.Token) == 0)
            {
                await process.WaitForExitAsync(limit.Token);
                logger.LogWarning("Die Umwandlung eines Bildes endete mit Code {ExitCode}.", process.ExitCode);
                throw new RejectedException("Das Bild ließ sich nicht umwandeln. Es ist beschädigt oder braucht zu viel Speicher.");
            }
            if (first[0] == Worker.Rejection)
                throw await RejectionAsync(result, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RejectedException("Das Umwandeln dauert zu lange. Versuch es mit einem anderen Zielformat.");
        }

        // Ab hier bestimmt der Empfänger das Tempo.
        limit.CancelAfter(Timeout.InfiniteTimeSpan);
        http.Response.ContentType = mediaType;
        await result.CopyToAsync(http.Response.Body, ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            logger.LogWarning("Die Umwandlung eines Bildes endete mittendrin mit Code {ExitCode}.", process.ExitCode);
            // Ein halbes Bild darf nicht als fertig ankommen.
            http.Abort();
        }
    }

    private static async Task SendAsync(Stream body, Stream stdin, CancellationToken ct)
    {
        var total = 0;
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            total += read;
            if (total > MaxBytes)
                throw TooLarge();
            try
            {
                await stdin.WriteAsync(chunk.AsMemory(0, read), ct);
            }
            catch (IOException)
            {
                // Der Prozess ist schon weg; warum, zeigt seine Ausgabe.
                return;
            }
        }
        await stdin.DisposeAsync();
    }

    private static async Task<RejectedException> RejectionAsync(Stream result, CancellationToken ct)
    {
        using var reader = new StreamReader(result, Encoding.UTF8);
        var status = int.Parse((await reader.ReadLineAsync(ct))!, CultureInfo.InvariantCulture);
        return new RejectedException(await reader.ReadToEndAsync(ct), status);
    }

    private static Process Start(string format, bool stripMetadata, long length, string folder)
    {
        // Nicht Environment.ProcessPath: das kann auch ein eigenes Programm sein, etwa in den Tests.
        var dotnet = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(dotnet)
        {
            ArgumentList =
            {
                typeof(Worker).Assembly.Location, format, stripMetadata.ToString(),
                length.ToString(CultureInfo.InvariantCulture),
            },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Die Einstellungen der Toolbox enthalten Geheimnisse und gehen diesen Prozess nichts an.
        var windows = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment.Clear();
        if (windows is not null)
            start.Environment["SystemRoot"] = windows;
        // Je nach System zählt ein anderer Name.
        foreach (var name in (string[])["MAGICK_TEMPORARY_PATH", "TMPDIR", "TEMP", "TMP"])
            start.Environment[name] = folder;
        // Die C-Bibliothek legt sonst je Kern eigene Vorräte an.
        start.Environment["MALLOC_ARENA_MAX"] = "2";
        // Sonst entstehen Dateien für Diagnosewerkzeuge in /tmp.
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        return Process.Start(start)!;
    }

    private static RejectedException TooLarge() => new(
        "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.", StatusCodes.Status413PayloadTooLarge);
}
