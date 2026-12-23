namespace Toolbox.Host.Data;

public class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public required string Name { get; set; }
    public bool Disabled { get; set; }
    public Guid SessionStamp { get; set; }
    public DateTime CreatedAt { get; set; }
}
