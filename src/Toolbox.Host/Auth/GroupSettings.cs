namespace Toolbox.Host.Auth;

/// <summary>Ob die Toolbox Gruppen aus Authelia liest, und welche davon Admins macht.</summary>
public sealed record GroupSettings(bool Enabled, string? AdminGroup)
{
    public static GroupSettings Read(IConfiguration config)
    {
        var enabled = config["Auth:Groups"] switch
        {
            null or "" => false,
            var value when bool.TryParse(value, out var parsed) => parsed,
            _ => throw new InvalidOperationException("Die Einstellung \"Auth:Groups\" muss \"true\" oder \"false\" sein."),
        };
        var adminGroup = config["Auth:AdminGroup"]?.Trim() is { Length: > 0 } group ? group : null;
        if (adminGroup is not null && !enabled)
            throw new InvalidOperationException(
                "Die Einstellung \"Auth:AdminGroup\" wirkt nur zusammen mit \"Auth:Groups\" = \"true\".");
        return new GroupSettings(enabled, adminGroup);
    }
}
