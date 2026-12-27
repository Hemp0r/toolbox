using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Host.Share;

internal sealed class PublicAccess(ShareSettings settings, IHttpContextAccessor accessor, CoreDbContext db) : IPublicAccess
{
    public string? Address => settings.Address;

    public void RequireAllowed()
    {
        // Ein Token oder ein KI-Agent soll nichts nach außen geben können, auch nicht aus Versehen.
        if (accessor.HttpContext?.User.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session) is not true)
            throw new RejectedException(T($"Making something available without login only works on the website."), 403);
        if (settings.Address is null)
            throw new RejectedException(T($"The setting Share__Url is missing for this."), 409);
    }

    public Task<bool> IsActiveAsync(Guid userId, CancellationToken ct)
        => db.Users.AnyAsync(user => user.Id == userId && !user.Disabled, ct);
}
