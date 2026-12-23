using System.Security.Claims;
using Toolbox.Abstractions;

namespace Toolbox.Host.Auth;

public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid Id => Guid.Parse(Claim(ToolboxClaims.UserId));

    public string Name => Claim(ToolboxClaims.Name);

    private string Claim(string type) => accessor.HttpContext?.User.FindFirstValue(type)
        ?? throw new InvalidOperationException("Außerhalb einer angemeldeten Anfrage gibt es keinen Nutzer.");
}
