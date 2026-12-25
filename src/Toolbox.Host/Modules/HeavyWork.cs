using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Toolbox.Abstractions;
using Toolbox.Worker;

namespace Toolbox.Host.Modules;

/// <summary>
/// Lässt jede schwere Aufgabe von einem eigenen Prozess erledigen (<see cref="WorkerProgram"/>). Sie braucht oft mehrere
/// hundert MB, und fremde Dateien laufen durch Bibliotheken in C: Geht dort der Speicher aus, stürzt etwas ab oder
/// hängt, trifft es nur diese Aufgabe und nicht die Toolbox. Gespeichert wird nichts.
/// </summary>
internal sealed class HeavyWork(TimeProvider time, ILogger<HeavyWork> logger) : IHeavyWork
{
    // Cloudflare wartet nur 100 Sekunden auf den Anfang der Antwort.
    private static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(90);

    // Wer später drankäme, hätte kaum noch Zeit zum Rechnen.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    // Der Container hat 768 MB, das reicht nur für eine Aufgabe zugleich.
    private readonly SemaphoreSlim _turn = new(1);

    public async Task RunAsync(HttpContext http, HeavyJob job, CancellationToken ct)
    {
        var length = http.Request.ContentLength ?? 0;
        if (length > job.MaxInputBytes)
            throw TooLarge(job);

        // Zählt ab hier, also auch das Warten.
        using var limit = new CancellationTokenSource(MaxDuration, time);
        await WaitForTurnAsync(ct);
        DirectoryInfo? folder = null;
        try
        {
            // Für Zwischendateien. Bricht der Prozess ab, räumt er sie nicht selbst weg.
            folder = Directory.CreateTempSubdirectory("toolbox-aufgabe-");
            using var process = Start(job, length, folder.FullName);
            try
            {
                await RunAsync(process, http, job, limit, ct);
            }
            finally
            {
                // Erst wenn er wirklich weg ist, ist sein Speicher für die nächste Aufgabe frei.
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

    private async Task WaitForTurnAsync(CancellationToken ct)
    {
        using var waiting = new CancellationTokenSource(MaxWait, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token, ct);
        try
        {
            // Nur so, nicht mit "Task.WaitAsync": Das gäbe zwar auf, der Platz ginge später aber an niemanden.
            await _turn.WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RejectedException(
                "Die Toolbox ist gerade beschäftigt. Versuch es gleich noch einmal.",
                StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task RunAsync(
        Process process, HttpContext http, HeavyJob job, CancellationTokenSource limit, CancellationToken ct)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        var result = process.StandardOutput.BaseStream;
        var first = new byte[1];
        try
        {
            await SendAsync(http.Request.Body, process.StandardInput.BaseStream, job, either.Token);
            var any = await result.ReadAsync(first, either.Token) > 0;
            if (any && first[0] == WorkerProgram.Rejection && await ReadRejectionAsync(result, either.Token) is { } rejection)
                throw rejection;
            if (!any || first[0] != WorkerProgram.Result)
            {
                // Was auch immer er noch schreibt, liest niemand mehr.
                process.StandardOutput.Close();
                await process.WaitForExitAsync(either.Token);
                logger.LogWarning(
                    "{Program} endete ohne Ergebnis mit Code {ExitCode}.", NameOf(job), process.ExitCode);
                throw new RejectedException(job.Failed);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RejectedException(job.TooSlow);
        }

        http.Response.ContentType = job.MediaType;
        try
        {
            await ForwardAsync(result, http.Response.Body, limit, either.Token, ct);
            await process.WaitForExitAsync(either.Token);
            if (process.ExitCode == 0)
                return;
            logger.LogWarning("{Program} endete mittendrin mit Code {ExitCode}.", NameOf(job), process.ExitCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("{Program} hing mittendrin und wurde beendet.", NameOf(job));
        }
        // Ein halbes Ergebnis darf nicht als fertig ankommen.
        http.Abort();
    }

    /// <summary>
    /// Auf jedes Stück wartet der Kern so lange wie auf das erste: Hängt das Programm, belegte es sonst den Platz für
    /// alle Module. Beim Verschicken läuft keine Frist, da bestimmt der Empfänger das Tempo.
    /// </summary>
    private static async Task ForwardAsync(
        Stream result, Stream response, CancellationTokenSource limit, CancellationToken limited, CancellationToken ct)
    {
        var chunk = new byte[81920];
        while (true)
        {
            limit.CancelAfter(MaxDuration);
            var read = await result.ReadAsync(chunk, limited);
            if (read == 0)
                return;
            limit.CancelAfter(Timeout.InfiniteTimeSpan);
            await response.WriteAsync(chunk.AsMemory(0, read), ct);
        }
    }

    private static async Task SendAsync(Stream body, Stream stdin, HeavyJob job, CancellationToken ct)
    {
        long total = 0;
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, ct)) > 0)
        {
            total += read;
            if (total > job.MaxInputBytes)
                throw TooLarge(job);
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

    /// <returns>null, wenn es keine Ablehnung ist, sondern nur so anfängt.</returns>
    private static async Task<RejectedException?> ReadRejectionAsync(Stream result, CancellationToken ct)
    {
        using var reader = new StreamReader(result, Encoding.UTF8);
        return int.TryParse(await reader.ReadLineAsync(ct), CultureInfo.InvariantCulture, out var status)
            ? new RejectedException(await reader.ReadToEndAsync(ct), status)
            : null;
    }

    private static Process Start(HeavyJob job, long length, string folder)
    {
        // Nicht Environment.ProcessPath: das kann auch ein eigenes Programm sein, etwa in den Tests.
        var dotnet = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(job.Program.Assembly.Location);
        foreach (var argument in job.Arguments)
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add(length.ToString(CultureInfo.InvariantCulture));
        // Die Einstellungen der Toolbox enthalten Geheimnisse und gehen diesen Prozess nichts an.
        var windows = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment.Clear();
        if (windows is not null)
            start.Environment["SystemRoot"] = windows;
        // Je nach System zählt ein anderer Name, und ImageMagick hat einen eigenen.
        foreach (var name in (string[])["TMPDIR", "TEMP", "TMP", "MAGICK_TEMPORARY_PATH"])
            start.Environment[name] = folder;
        // Die C-Bibliothek legt sonst je Kern eigene Vorräte an.
        start.Environment["MALLOC_ARENA_MAX"] = "2";
        // Sonst entstehen Dateien für Diagnosewerkzeuge in /tmp.
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        return Process.Start(start)!;
    }

    private static string? NameOf(HeavyJob job) => job.Program.Assembly.GetName().Name;

    private static RejectedException TooLarge(HeavyJob job)
        => new(job.TooLarge, StatusCodes.Status413PayloadTooLarge);
}
