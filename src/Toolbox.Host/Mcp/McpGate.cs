namespace Toolbox.Host.Mcp;

/// <summary>
/// Trennt den MCP-Port vom normalen und lässt dort nur direkte Verbindungen erlaubter Adressen durch. Alles hängt
/// am Port, an dem die Verbindung ankam, nie an Kopfzeilen: die kann jeder schreiben.
/// </summary>
public static class McpGate
{
    private static readonly string[] ProxyHeaders = ["X-Real-IP", "Forwarded", "Via", "True-Client-IP"];
    private static readonly string[] ProxyHeaderPrefixes = ["X-Forwarded-", "CF-"];

    private sealed class McpRequest;

    /// <summary>Ob die Anfrage am MCP-Port ankam und dort durchgelassen wurde.</summary>
    public static bool IsMcpRequest(HttpContext context) => context.Features.Get<McpRequest>() is not null;

    /// <summary>Muss vor <c>UseTrustedProxyHeaders</c> stehen: das ersetzt die Adresse der Verbindung.</summary>
    public static IApplicationBuilder UseMcpGate(this IApplicationBuilder app, McpSettings settings)
        => app.Use((context, next) =>
        {
            var isMcpPath = IsMcpPath(context.Request.Path);
            if (!settings.Enabled || context.Connection.LocalPort != settings.Port)
                return isMcpPath ? Refuse(context, StatusCodes.Status404NotFound) : next(context);

            if (FindReason(context, settings) is { } reason)
            {
                // Ohne das "::ffff:" vor IPv4, damit die Adresse so in die Einstellung passt.
                var address = context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped
                    ? mapped.MapToIPv4()
                    : context.Connection.RemoteIpAddress;
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(McpGate)).LogWarning(
                    "MCP-Anfrage von {Address} abgelehnt: {Reason}",
                    address?.ToString() ?? "unbekannt", reason);
                return Refuse(context, StatusCodes.Status403Forbidden);
            }
            if (!isMcpPath)
                return Refuse(context, StatusCodes.Status404NotFound);

            context.Features.Set(new McpRequest());
            return next(context);
        });

    private static string? FindReason(HttpContext context, McpSettings settings)
    {
        var forwarded = context.Request.Headers.Keys.FirstOrDefault(name =>
            ProxyHeaders.Contains(name, StringComparer.OrdinalIgnoreCase)
            || ProxyHeaderPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        if (forwarded is not null)
            return $"über einen Proxy weitergeleitet (Kopfzeile {forwarded})";

        return settings.Allows(context.Connection.RemoteIpAddress)
            ? null
            : "Adresse steht nicht in Mcp:AllowedNetworks";
    }

    /// <summary>Genau /api/&lt;id&gt;/mcp, wie das Routing ohne Groß- und Kleinschreibung und auch mit "/" am Ende.</summary>
    private static bool IsMcpPath(PathString path)
        => path.Value?.TrimEnd('/').Split('/') is ["", var api, { Length: > 0 }, var mcp]
            && api.Equals("api", StringComparison.OrdinalIgnoreCase)
            && mcp.Equals("mcp", StringComparison.OrdinalIgnoreCase);

    private static Task Refuse(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }
}
