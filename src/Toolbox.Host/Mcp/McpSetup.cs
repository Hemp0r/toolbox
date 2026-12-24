using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Mcp;

/// <summary>Bindet den MCP-Server in den Kern ein. Den Zugang zum Port prüft vorher <see cref="McpGate"/>.</summary>
public static class McpSetup
{
    public static IServiceCollection AddToolboxMcp(this IServiceCollection services)
    {
        services.AddSingleton<McpTools>();
        services.AddMcpServer(options => options.ServerInfo = new Implementation { Name = "Toolbox", Version = "1" })
            .WithHttpTransport(options =>
            {
                options.SessionMode = HttpServerSessionMode.Stateless;
                options.ConfigureSessionOptions = (context, server, _) =>
                {
                    server.ToolCollection = context.RequestServices.GetRequiredService<McpTools>().For(context.User);
                    return Task.CompletedTask;
                };
            });
        return services;
    }

    /// <summary>Hängt den Endpunkt ein. Nur Tokens für KI-Agenten kommen durch.</summary>
    public static void MapToolboxMcp(this IEndpointRouteBuilder routes)
        => routes.MapMcp(McpTools.Path)
            .RequireAuthorization(policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(ToolboxClaims.Kind, ToolboxClaims.Agent))
            .ExcludeFromDescription();
}
