namespace Toolbox.Abstractions;

/// <summary>Regelmäßige Aufräumarbeit, die der Kern ausführt.</summary>
public interface ICleanupTask
{
    Task RunAsync(CancellationToken ct);
}
