using Toolbox.Abstractions;
using Toolbox.Worker;

namespace Toolbox.Host.Modules;

/// <summary>
/// Lässt jede schwere Aufgabe von einem eigenen Prozess erledigen (<see cref="WorkerProgram"/>). Sie braucht oft mehrere
/// hundert MB, und fremde Dateien laufen durch Bibliotheken in C: Geht dort der Speicher aus, stürzt etwas ab oder
/// hängt, trifft es nur diese Aufgabe und nicht die Toolbox. Gespeichert wird nichts.
/// </summary>
internal sealed class HeavyWork(HeavyTurn turn, TimeProvider time, ILogger<HeavyWork> logger) : IHeavyWork
{
    public async Task RunAsync(HttpContext http, HeavyJob job, CancellationToken ct)
    {
        HeavyProcess.CheckLength(http, job);
        // Zählt ab hier, also auch das Warten.
        var start = time.GetTimestamp();
        using var place = await turn.EnterAsync(moduleId: null, ct);
        await HeavyProcess.RunAsync(http, job, HeavyTurn.MaxDuration - time.GetElapsedTime(start), time, logger, ct);
    }
}
