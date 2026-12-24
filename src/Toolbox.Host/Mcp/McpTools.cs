using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Mcp;

/// <summary>
/// Stellt die Werkzeuge eines Moduls unter /api/&lt;id&gt;/mcp bereit. Welche ein Agent sieht, entscheidet jede
/// Anfrage neu nach dem Recht seines Tokens.
/// </summary>
public static partial class McpTools
{
    /// <summary>Alle Werkzeuge eines Moduls, am Endpunkt hinterlegt.</summary>
    private sealed record Toolset(IReadOnlyList<(McpServerTool Tool, bool Writes)> Tools);

    // Umlaute bleiben lesbar. Das Ergebnis landet nie in HTML, sondern als JSON beim Agenten.
    private static readonly JsonSerializerOptions Json = new(McpJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IServiceCollection AddToolboxMcp(this IServiceCollection services)
    {
        services.AddMcpServer(options => options.ServerInfo = new Implementation { Name = "Toolbox", Version = "1" })
            .WithHttpTransport(options =>
            {
                options.SessionMode = HttpServerSessionMode.Stateless;
                options.ConfigureSessionOptions = (context, server, _) =>
                {
                    var write = context.User.HasClaim(claim => claim.Type == ToolboxClaims.Write);
                    server.ToolCollection = [];
                    foreach (var (tool, writes) in context.GetEndpoint()!.Metadata.GetRequiredMetadata<Toolset>().Tools)
                        if (write || !writes)
                            server.ToolCollection.Add(tool);
                    return Task.CompletedTask;
                };
            });
        return services;
    }

    /// <summary>Hängt den Endpunkt ein. Nur Agenten-Tokens für dieses Modul kommen durch.</summary>
    public static void MapModuleTools(this IEndpointRouteBuilder routes, string moduleId, ModuleTools tools)
    {
        var services = routes.ServiceProvider;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(McpTools));
        var toolset = new Toolset([.. tools.All.Select(tool => (Create(tool, services, logger), tool.Writes))]);

        var group = routes.MapGroup(PathOf(moduleId));
        group.RequireAuthorization(policy => policy
            .RequireAuthenticatedUser()
            .RequireClaim(ToolboxClaims.Kind, ToolboxClaims.Agent)
            .RequireClaim(ToolboxClaims.Module, moduleId));
        group.WithMetadata(toolset).ExcludeFromDescription();
        group.MapMcp();
    }

    /// <returns>Warum das Modul so nicht geht; null, wenn alles stimmt.</returns>
    public static string? FindError(string moduleId, ModuleTools tools, IEnumerable<Endpoint> endpoints)
    {
        if (tools.All.Count == 0)
            return "Das Modul meldet keine MCP-Werkzeuge an (MapTools).";

        var names = new HashSet<string>();
        foreach (var name in tools.All.Select(tool => tool.Name))
        {
            if (!ValidName().IsMatch(name) || !name.StartsWith($"{moduleId}_", StringComparison.Ordinal))
                return $"Der Werkzeugname \"{name}\" ist ungültig. Erlaubt sind a-z, 0-9 und \"_\", "
                    + $"beginnend mit \"{moduleId}_\".";
            if (!names.Add(name))
                return $"Der Werkzeugname \"{name}\" ist doppelt.";
        }

        var reserved = PathOf(moduleId);
        return endpoints.OfType<RouteEndpoint>().Any(e =>
            $"/{e.RoutePattern.RawText?.Trim('/')}/".StartsWith($"{reserved}/", StringComparison.OrdinalIgnoreCase))
            ? $"Die Route {reserved} gehört dem Kern."
            : null;
    }

    private static string PathOf(string moduleId) => $"/api/{moduleId}/mcp";

    private static McpServerTool Create(ModuleTool tool, IServiceProvider services, ILogger logger)
        => new SafeTool(
            McpServerTool.Create(tool.Handler, new McpServerToolCreateOptions
            {
                // Damit Dienste nicht als Parameter für den Agenten erscheinen.
                Services = services,
                Name = tool.Name,
                Description = tool.Description,
                ReadOnly = !tool.Writes,
                Destructive = tool.Destructive,
                OpenWorld = false,
                SerializerOptions = Json,
            }),
            logger);

    // 64 Zeichen ist die Grenze vieler Agenten.
    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,63}\z")]
    private static partial Regex ValidName();

    /// <summary>Macht aus jedem Fehler einen lesbaren Text, ohne Interna zu verraten.</summary>
    private sealed class SafeTool(McpServerTool inner, ILogger logger) : DelegatingMcpServerTool(inner)
    {
        public override async ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            try
            {
                return await base.InvokeAsync(request, cancellationToken);
            }
            catch (RejectedException ex)
            {
                return Error(ex.Message);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                // Ohne die Meldung, sie kann Teile des Inhalts nennen.
                logger.LogWarning("Werkzeug {Tool}: ungültige Argumente ({Type})", ProtocolTool.Name, ex.GetType().Name);
                return Error("Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Werkzeug {Tool} ist fehlgeschlagen", ProtocolTool.Name);
                return Error("Unerwarteter Fehler. Die Ursache steht im Log der Toolbox.");
            }
        }

        private static CallToolResult Error(string message)
            => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
    }
}
