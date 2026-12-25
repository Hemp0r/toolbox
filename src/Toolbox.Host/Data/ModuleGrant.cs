namespace Toolbox.Host.Data;

public enum GrantKind
{
    User,
    Group,
}

/// <summary>Ein Nutzer oder eine Gruppe, die ein eingeschränktes Modul benutzen darf.</summary>
public class ModuleGrant
{
    public required string ModuleId { get; set; }
    public GrantKind Kind { get; set; }

    /// <summary>Die Nutzer-ID im Format "D" oder der Name der Gruppe.</summary>
    public required string Subject { get; set; }
}
