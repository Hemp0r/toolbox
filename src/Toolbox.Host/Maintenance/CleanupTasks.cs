using System.Collections.Concurrent;
using Toolbox.Abstractions;

namespace Toolbox.Host.Maintenance;

/// <summary>
/// Erzeugt jede registrierte <see cref="ICleanupTask"/> einzeln. <c>GetServices</c> baut alle auf einmal,
/// eine nicht erzeugbare Aufgabe würde damit jede andere verhindern.
/// </summary>
public sealed class CleanupTasks(IServiceCollection services) : IDisposable
{
    private readonly ConcurrentDictionary<ServiceDescriptor, ICleanupTask> _singletons = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<ServiceDescriptor> Registrations =>
        services.Where(d => !d.IsKeyedService && d.ServiceType == typeof(ICleanupTask)).ToList();

    /// <param name="root">Für Singletons; alle anderen bekommen einen eigenen Scope.</param>
    public async Task RunAsync(ServiceDescriptor registration, IServiceProvider root, CancellationToken ct)
    {
        if (registration.Lifetime == ServiceLifetime.Singleton)
        {
            if (!_singletons.TryGetValue(registration, out var singleton))
                _singletons[registration] = singleton = Create(registration, root);
            await singleton.RunAsync(ct);
            return;
        }

        await using var scope = root.CreateAsyncScope();
        var task = Create(registration, scope.ServiceProvider);
        try
        {
            await task.RunAsync(ct);
        }
        finally
        {
            // Selbst erzeugt, also räumt auch nicht der Scope sie weg.
            if (IsOwned(registration) && task is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (IsOwned(registration))
                (task as IDisposable)?.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var (registration, task) in _singletons)
            if (IsOwned(registration))
                (task as IDisposable)?.Dispose();
    }

    // Nur was hier konstruiert wurde. Instanzen und Factory-Ergebnisse können jemand anderem gehören.
    private static bool IsOwned(ServiceDescriptor registration) => registration.ImplementationType is not null;

    private static ICleanupTask Create(ServiceDescriptor registration, IServiceProvider provider)
        => (ICleanupTask)(registration.ImplementationInstance
            ?? registration.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, registration.ImplementationType!));
}
