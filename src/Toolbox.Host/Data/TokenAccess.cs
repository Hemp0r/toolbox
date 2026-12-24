using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Host.Data;

/// <summary>Wofür ein Token gilt: entweder für die normale API oder für KI-Agenten am MCP-Port, nie für beides.</summary>
[JsonConverter(typeof(TokenAccessConverter))]
public enum TokenAccess
{
    Api,
    AgentRead,
    AgentWrite,
}

/// <summary>Nur die Namen, keine Zahlen: sonst käme auch ein Wert an, den es nicht gibt.</summary>
internal sealed class TokenAccessConverter()
    : JsonStringEnumConverter<TokenAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);
