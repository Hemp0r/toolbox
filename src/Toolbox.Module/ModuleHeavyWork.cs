using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Module;

/// <summary>
/// Startet den Rechenprozess im Modul. Eine Sperre hat es nicht: Den einen Platz für alle Module hat der Kern schon vergeben, bevor
/// die Anfrage ankommt.
/// </summary>
internal sealed class ModuleHeavyWork(TimeProvider time, ILogger<ModuleHeavyWork> logger) : IHeavyWork
{
    /// <summary>So viel früher als der Kern gibt das Modul auf. Dann liest der Nutzer den Text aus <see cref="HeavyJob"/>.</summary>
    private static readonly TimeSpan Before = TimeSpan.FromSeconds(2);

    /// <exception cref="InvalidOperationException">Die Route fehlt in module.json, also rechnet womöglich gerade noch jemand.</exception>
    public Task RunAsync(HttpContext http, HeavyJob job, CancellationToken ct)
    {
        if (!int.TryParse(
            http.Request.Headers[ModuleProtocol.Heavy], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            throw new InvalidOperationException(
                $"The route \"{http.Request.Method} {RouteOf(http)}\" is missing under \"heavy\" in module.json.");
        return HeavyProcess.RunAsync(http, job, TimeSpan.FromSeconds(seconds) - Before, time, logger, ct);
    }

    /// <summary>So, wie sie in module.json stehen muss: hinter /api/&lt;id&gt;, klein und ohne Schrägstrich am Ende.</summary>
    private static string RouteOf(HttpContext http)
    {
        var parts = http.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', parts.Skip(2)).ToLowerInvariant();
    }
}
