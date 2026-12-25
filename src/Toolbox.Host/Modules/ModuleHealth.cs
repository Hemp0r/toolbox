using Microsoft.Extensions.Diagnostics.HealthChecks;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <summary>Meldet fehlerhafte und gestörte Module, außer denen, die ein Admin abgeschaltet hat.</summary>
internal sealed class ModuleHealth(ModuleCatalog catalog, ModuleStates states, ModuleProcesses processes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var broken = catalog.Entries.Where(e => !e.IsActive || e.SetupError is not null || processes.StateOf(e.Id) == ModuleState.Broken).Select(e => e.Id).ToList();
        return broken is [] || !broken.Except(await states.DisabledAsync(cancellationToken)).Any()
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded();
    }
}
