using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Modules;

/// <summary>Welche Module ein Admin abgeschaltet hat. Fragt jedes Mal die Datenbank, damit es sofort gilt.</summary>
public sealed class ModuleStates(CoreDbContext db)
{
    public async Task<IReadOnlySet<string>> DisabledAsync(CancellationToken ct)
        => (await db.Modules.Where(m => m.Disabled).Select(m => m.ModuleId).ToListAsync(ct)).ToHashSet();
}
