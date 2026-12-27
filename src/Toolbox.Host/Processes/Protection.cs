using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Toolbox.Host.Processes;

/// <summary>Was dieser Server bei Modulen im eigenen Prozess wirklich absperren kann.</summary>
/// <param name="Files">Dateien des Kerns und anderer Module. Ohne das ist ein Modul so mächtig wie der Kern.</param>
/// <param name="Network">Verbindungen über TCP.</param>
/// <param name="Signals">Andere Prozesse beenden.</param>
public sealed record Protection(bool Files, bool Network, bool Signals)
{
    private static readonly TimeSpan CheckWithin = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Protection None { get; } = new(false, false, false);

    /// <summary>Fragt den Starter, der es ausprobiert. Ohne verlässliche Antwort gilt nichts als geschützt.</summary>
    /// <param name="starter">null, wo es keinen gibt, also außerhalb des Images.</param>
    public static Protection Detect(string? starter, ILogger logger)
    {
        if (string.IsNullOrEmpty(starter))
            return None;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(starter, ["--check"]) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(CheckWithin))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("No answer after 10 seconds.");
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"It ended with code {process.ExitCode}.");
            return JsonSerializer.Deserialize<Protection>(output.GetAwaiter().GetResult(), Json)
                ?? throw new JsonException("Empty answer.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or JsonException or IOException)
        {
            logger.LogError(ex, "The starter {Starter} does not say what it can lock down. Modules are considered unprotected", starter);
            return None;
        }
    }
}

/// <summary>Das Programm, das Module abschottet, bevor es sie startet.</summary>
/// <param name="Path">null: Module starten ohne Schutz direkt.</param>
public sealed record ProcessStarter(string? Path, Protection Protection)
{
    public static ProcessStarter None { get; } = new(null, Protection.None);
}
