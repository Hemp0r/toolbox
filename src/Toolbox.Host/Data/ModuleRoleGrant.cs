namespace Toolbox.Host.Data;

/// <summary>Ein Nutzer oder eine Gruppe mit einer Rolle in einem Modul. Benutzen darf er es dadurch noch nicht.</summary>
public class ModuleRoleGrant
{
    public required string ModuleId { get; set; }

    /// <summary>Die ID aus module.json.</summary>
    public required string Role { get; set; }

    public GrantKind Kind { get; set; }

    /// <summary>Wie bei <see cref="ModuleGrant.Subject"/>.</summary>
    public required string Subject { get; set; }
}
