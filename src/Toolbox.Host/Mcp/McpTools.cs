using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Mcp;

/// <summary>
/// Der MCP-Server der Toolbox: eine Adresse für alle Module. Zugang, Rechte und Fehler regelt der Kern, Module
/// hängen nur ihre Werkzeuge ein. Welche ein Agent sieht, entscheidet jede Anfrage neu nach Modulen und Recht
/// seines Tokens und nach dem Zugriff seines Nutzers.
/// </summary>
public sealed partial class McpTools(IServiceProvider services, ILogger<McpTools> logger)
{
    public const string Path = "/mcp";

    private readonly Lock _changing = new();

    // Wird ersetzt, nie geändert: Zugleich lesen es Anfragen von Agenten.
    private volatile (string ModuleId, McpServerTool Tool, bool Writes)[] _all = [];

    // Umlaute bleiben lesbar. Das Ergebnis landet nie in HTML, sondern als JSON beim Agenten.
    private static readonly JsonSerializerOptions Json = new(McpJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Alle Werkzeuge, ohne Rücksicht auf Rechte.</summary>
    public IEnumerable<McpServerTool> All => _all.Select(entry => entry.Tool);

    /// <summary>Übernimmt die geprüften Werkzeuge eines Moduls, alle oder keines.</summary>
    public void Add(string moduleId, ModuleTools tools)
        => Add([.. tools.All.Select(tool => (moduleId, Create(tool), tool.Writes))]);

    /// <summary>Dasselbe für ein Modul im eigenen Prozess. Seine bisherigen Werkzeuge ersetzt es in einem Schritt.</summary>
    public void Set(InstalledModule module, IReadOnlyList<ModuleToolInfo> tools)
    {
        var own = Create(module, tools);
        lock (_changing)
            _all = [.. _all.Where(entry => entry.ModuleId != module.Id), .. own];
    }

    private (string ModuleId, McpServerTool Tool, bool Writes)[] Create(InstalledModule module, IReadOnlyList<ModuleToolInfo> tools)
    {
        var calls = services.GetRequiredService<ModuleCalls>();
        return [.. tools.Select(tool =>
            (module.Id, (McpServerTool)new SafeTool(new ProcessTool(module, tool, calls), logger), tool.Writes))];
    }

    /// <returns>Warum <see cref="Set"/> damit scheitern würde; null, wenn alles stimmt.</returns>
    public string? FindError(InstalledModule module, IReadOnlyList<ModuleToolInfo> tools)
    {
        if (FindError(module.Id, tools.Select(tool => tool?.Name)) is { } error)
            return error;
        try
        {
            Create(module, tools);
            return null;
        }
        catch (Exception ex)
        {
            return $"Einhängen fehlgeschlagen: {ex.Message}";
        }
    }

    public void Remove(string moduleId)
    {
        lock (_changing)
            _all = [.. _all.Where(entry => entry.ModuleId != moduleId)];
    }

    private void Add((string, McpServerTool, bool)[] tools)
    {
        lock (_changing)
            _all = [.. _all, .. tools];
    }

    /// <returns>Warum die Werkzeuge so nicht gehen; null, wenn alles stimmt.</returns>
    public static string? FindError(string moduleId, IEnumerable<string?> toolNames)
    {
        // Der Anfang mit der ID hält die Namen auch über alle Module eindeutig.
        var names = new HashSet<string>();
        foreach (var name in toolNames)
        {
            if (name is null || !ValidName().IsMatch(name) || !name.StartsWith($"{moduleId}_", StringComparison.Ordinal))
                return $"Der Werkzeugname \"{name}\" ist ungültig. Erlaubt sind a-z, 0-9 und \"_\", "
                    + $"beginnend mit \"{moduleId}_\".";
            if (!names.Add(name))
                return $"Der Werkzeugname \"{name}\" ist doppelt.";
        }
        return null;
    }

    /// <summary>Was dieser Agent sieht und benutzen darf.</summary>
    /// <param name="usable">Die Module, die sein Nutzer gerade benutzen darf.</param>
    public McpServerPrimitiveCollection<McpServerTool> For(ClaimsPrincipal agent, IReadOnlySet<string> usable)
    {
        var write = agent.HasClaim(claim => claim.Type == ToolboxClaims.Write);
        var visible = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var (moduleId, tool, writes) in _all)
            if ((write || !writes) && usable.Contains(moduleId)
                && agent.HasClaim(ToolboxClaims.Module, moduleId))
                visible.Add(tool);
        return visible;
    }

    private McpServerTool Create(ModuleTool tool)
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

    /// <summary>Ein Werkzeug, das im Prozess seines Moduls läuft.</summary>
    private sealed class ProcessTool(InstalledModule module, ModuleToolInfo tool, ModuleCalls calls) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = tool.Name,
            Description = tool.Description,
            InputSchema = tool.InputSchema,
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = !tool.Writes,
                DestructiveHint = tool.Destructive,
                OpenWorldHint = false,
            },
        };

        public override IReadOnlyList<object> Metadata => [];

        public override async ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            var arguments = JsonSerializer.SerializeToElement(
                request.Params.Arguments ?? new Dictionary<string, JsonElement>(), Json);
            var result = await calls.ToolAsync(module, tool.Name, arguments, request.User!, cancellationToken);
            return new CallToolResult { Content = [.. Texts(result).Select(text => new TextContentBlock { Text = text })] };
        }

        // So teilt es auch die MCP-Bibliothek bei Werkzeugen im Kern auf.
        private static IEnumerable<string> Texts(JsonElement? result) => result switch
        {
            null => [],
            { ValueKind: JsonValueKind.String } text => [text.GetString()!],
            { ValueKind: JsonValueKind.Array } list when list.GetArrayLength() > 0
                && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String)
                => list.EnumerateArray().Select(item => item.GetString()!),
            { } other => [JsonSerializer.Serialize(other, Json)],
        };
    }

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
