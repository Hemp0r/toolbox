using Microsoft.AspNetCore.Http;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>Der Nutzer aus den Kopfzeilen des Kerns. Geprüft ist er dort schon.</summary>
internal sealed class ModuleUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid Id => Guid.Parse(Header(ModuleProtocol.User));

    public string Name => Uri.UnescapeDataString(Header(ModuleProtocol.UserName));

    public bool HasRole(string role)
        => accessor.HttpContext?.Request.Headers[ModuleProtocol.Roles].ToString()
            .Split(',', StringSplitOptions.TrimEntries).Contains(role, StringComparer.Ordinal) ?? false;

    private string Header(string name)
        => accessor.HttpContext?.Request.Headers[name].ToString() is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("There is no user outside of a user's request.");
}
