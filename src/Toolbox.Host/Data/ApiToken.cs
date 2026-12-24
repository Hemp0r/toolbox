namespace Toolbox.Host.Data;

public class ApiToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string Name { get; set; }
    public required string Hash { get; set; }
    public string[] Modules { get; set; } = [];
    public TokenAccess Access { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
