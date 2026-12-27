using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <param name="Api">Was es über seine API sagt, geprüft; null, wenn nichts Brauchbares dabei ist.</param>
public sealed record ModuleTrial(ModuleInfo Info, byte[]? Api);

/// <summary>
/// Ein angehaltenes Modul: Es läuft kein Prozess, und neue Anfragen warten. Solange lassen sich seine Daten und sein Paket
/// ändern. Mit dem Ende geht es für die Wartenden weiter, mit dem Modul, das dann im Katalog steht.
/// </summary>
public sealed class ModuleHold : IAsyncDisposable
{
    private readonly Func<InstalledModule, CancellationToken, Task> _prepareData;
    private readonly Func<InstalledModule, CancellationToken, Task<ModuleTrial>> _try;
    private readonly Action _release;

    internal ModuleHold(
        Func<InstalledModule, CancellationToken, Task> prepareData, Func<InstalledModule, CancellationToken, Task<ModuleTrial>> @try,
        Action release)
    {
        _prepareData = prepareData;
        _try = @try;
        _release = release;
    }

    /// <summary>Bringt die Daten auf den Stand, den dieses Modul erwartet. Sind sie schon dort, passiert nichts.</summary>
    /// <exception cref="ModuleStartException">Es ging nicht. Die Daten können dann halb geändert sein.</exception>
    public Task PrepareDataAsync(InstalledModule module, CancellationToken ct) => _prepareData(module, ct);

    /// <summary>Startet das Modul, prüft, ob es das richtige ist, und beendet es wieder.</summary>
    /// <exception cref="ModuleStartException">Es startet nicht.</exception>
    public Task<ModuleTrial> TryAsync(InstalledModule module, CancellationToken ct) => _try(module, ct);

    public ValueTask DisposeAsync()
    {
        _release();
        return ValueTask.CompletedTask;
    }
}
