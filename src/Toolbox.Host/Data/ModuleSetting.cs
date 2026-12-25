namespace Toolbox.Host.Data;

/// <summary>Was ein Admin an einem Modul geändert hat. Ohne Eintrag ist es an und für alle da.</summary>
public class ModuleSetting
{
    public required string ModuleId { get; set; }
    public bool Disabled { get; set; }

    /// <summary>Nur für die Nutzer und Gruppen aus <see cref="ModuleGrant"/>.</summary>
    public bool Restricted { get; set; }
}
