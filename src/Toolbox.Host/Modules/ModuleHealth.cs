using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Toolbox.Host.Modules;

/// <summary>Meldet fehlerhafte Module, außer denen, die ein Admin abgeschaltet hat.</summary>
internal sealed class ModuleHealth(ModuleCatalog catalog, ModuleStates states) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var broken = catalog.Entries.Where(e => !e.IsActive).Select(e => e.Id).ToList();
        return broken is [] || !broken.Except(await states.DisabledAsync(cancellationToken)).Any()
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded();
    }
}
