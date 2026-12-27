using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>Beantwortet aus den Kopfzeilen des Kerns, was ein Modul im Kern direkt fragt.</summary>
internal sealed class ModulePublicAccess(IHttpContextAccessor accessor, ModuleSettings settings) : IPublicAccess
{
    public string? Address => settings.PublicUrl;

    public void RequireAllowed()
    {
        // Ein Token oder ein KI-Agent soll nichts nach außen geben können, auch nicht aus Versehen.
        if (accessor.HttpContext?.Request.Headers[ModuleProtocol.Caller].ToString() != ModuleProtocol.CallerSession)
            throw new RejectedException(T($"Making something available without login only works on the website."), 403);
        if (Address is null)
            throw new RejectedException(T($"The setting Share__Url is missing for this."), 409);
    }

    public Task<bool> IsActiveAsync(Guid userId, CancellationToken ct)
    {
        // Ohne die Liste wüsste es niemand. "true" gäbe dann Einträge Gesperrter heraus.
        if (accessor.HttpContext?.Request.Headers.TryGetValue(ModuleProtocol.BlockedUsers, out var blocked) is not true)
            throw new InvalidOperationException("Only a public route can ask whether a user is active.");
        return Task.FromResult(!blocked.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(id => Guid.Parse(id) == userId));
    }
}
