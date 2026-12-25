using Microsoft.AspNetCore.Http;

namespace Toolbox.Abstractions;

/// <summary>Was ein Programm des Moduls in einem eigenen Prozess tun soll, und was der Nutzer liest, wenn es scheitert.</summary>
public sealed record HeavyJob
{
    /// <summary>
    /// Die Klasse mit <c>Main</c>. Gestartet wird die DLL, in der sie liegt; das Gegenstück dort ist
    /// <c>WorkerProgram.Run</c> aus Toolbox.Worker.
    /// </summary>
    public required Type Program { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Der Content-Type des Ergebnisses.</summary>
    public required string MediaType { get; init; }

    public required long MaxInputBytes { get; init; }

    /// <summary>Für den Nutzer: Die Eingabe ist größer als <see cref="MaxInputBytes"/> (Status 413).</summary>
    public required string TooLarge { get; init; }

    /// <summary>Für den Nutzer: Die Zeit war um.</summary>
    public required string TooSlow { get; init; }

    /// <summary>Für den Nutzer: Das Programm endete ohne Ergebnis und ohne eigene Meldung, etwa weil der Speicher fehlte.</summary>
    public required string Failed { get; init; }
}

/// <summary>
/// Führt schwere Aufgaben aus, über alle Module nur eine zugleich: Der Speicher des Containers reicht nicht für zwei.
/// Stürzt das Programm ab oder hängt es, trifft das nur diese Aufgabe und nicht die Toolbox.
/// </summary>
public interface IHeavyWork
{
    /// <summary>
    /// Gibt den Body der Anfrage an das Programm und dessen Ergebnis als Antwort zurück. Lehnt mit
    /// <see cref="RejectedException"/> ab. Warten und Rechnen dauern zusammen höchstens 90 Sekunden, das Warten allein
    /// höchstens 30.
    /// </summary>
    Task RunAsync(HttpContext http, HeavyJob job, CancellationToken ct);
}
