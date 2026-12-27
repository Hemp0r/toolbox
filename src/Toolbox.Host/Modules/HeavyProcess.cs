using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Toolbox.Abstractions;
using Toolbox.Worker;

namespace Toolbox.Host.Modules;

/// <summary>
/// Startet das Programm für eine schwere Aufgabe (<see cref="WorkerProgram"/>) und reicht sein Ergebnis durch. Ohne Sperre, die hat
/// nur der Kern. Diese Datei wird auch in Toolbox.Module übersetzt, damit beide Wege gleich arbeiten.
/// </summary>
internal static class HeavyProcess
{
    private static readonly TimeSpan NextPieceWithin = TimeSpan.FromSeconds(90);

    /// <param name="untilResult">So lange darf es dauern, bis das Ergebnis anfängt.</param>
    /// <exception cref="RejectedException">Mit den Texten aus <paramref name="job"/> oder dem des Programms.</exception>
    public static async Task RunAsync(
        HttpContext http, HeavyJob job, TimeSpan untilResult, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        CheckLength(http, job);
        using var limit = new CancellationTokenSource(untilResult > TimeSpan.Zero ? untilResult : TimeSpan.Zero, time);
        // Für Zwischendateien. Bricht der Prozess ab, räumt er sie nicht selbst weg.
        var folder = Directory.CreateTempSubdirectory("toolbox-aufgabe-");
        try
        {
            using var process = Start(job, http.Request.ContentLength ?? 0, folder.FullName);
            try
            {
                await RunAsync(process, http, job, limit, logger, ct);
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
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Lehnt eine angekündigte zu große Eingabe ab, bevor jemand auf sie wartet.</summary>
    public static void CheckLength(HttpContext http, HeavyJob job)
    {
        if (http.Request.ContentLength > job.MaxInputBytes)
            throw TooLarge(job);
    }

    private static async Task RunAsync(
        Process process, HttpContext http, HeavyJob job, CancellationTokenSource limit, ILogger logger, CancellationToken ct)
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
                    "{Program} ended without a result, code {ExitCode}.", NameOf(job), process.ExitCode);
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
            logger.LogWarning("{Program} ended halfway through, code {ExitCode}.", NameOf(job), process.ExitCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("{Program} hung halfway through and was stopped.", NameOf(job));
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
            limit.CancelAfter(NextPieceWithin);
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
        var start = new ProcessStartInfo(DotnetHost.Path)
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
        start.Environment[WorkerProgram.Language] = CultureInfo.CurrentUICulture.Code();
        // Viele dieser Programme laufen ohne Kulturdaten und kennten sonst keine Sprache.
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY"] = "false";
        // Beides brauchen sie nicht, und es kostet Speicher. In der Projektdatei gälte es in einem Paket auch für das Modul selbst,
        // und das braucht Kulturdaten für die Sprache.
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        start.Environment["DOTNET_gcConcurrent"] = "0";
        return Process.Start(start)!;
    }

    private static string? NameOf(HeavyJob job) => job.Program.Assembly.GetName().Name;

    private static RejectedException TooLarge(HeavyJob job)
        => new(job.TooLarge, StatusCodes.Status413PayloadTooLarge);
}
