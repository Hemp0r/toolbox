namespace Toolbox.Host.Data;

public class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public required string Name { get; set; }
    public bool Disabled { get; set; }

    /// <summary>Über die Einrichtung oder "toolbox user admin". Die Admin-Gruppe steht hier nicht.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>Die Gruppen aus Authelia, Stand der letzten Anmeldung. Zählt nur, solange sie eingeschaltet sind.</summary>
    public string[] Groups { get; set; } = [];

    public DateTime? GroupsReadAt { get; set; }
    public Guid SessionStamp { get; set; }
    public DateTime CreatedAt { get; set; }
}
