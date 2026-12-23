using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

/// <summary>Löscht die abgelaufenen Snippets aller Nutzer.</summary>
public sealed class ExpiredSnippetsCleanup(SnippetsDbContext db, TimeProvider time) : ICleanupTask
{
    public Task RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return db.Snippets.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
    }
}
