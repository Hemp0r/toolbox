using System.Text.Json.Nodes;

namespace Toolbox.Tests;

/// <summary>Trägt öffentliche Wege in module.json eines Testpakets ein.</summary>
internal static class PublicPackage
{
    /// <param name="ways">Etwa "GET /s/{key}" oder "POST /s/{key} 10000", mit der Grenze am Ende.</param>
    public static void Set(JsonObject manifest, params string[] ways)
    {
        manifest["rights"] = new JsonArray("public");
        manifest["public"] = new JsonArray([.. ways.Select(way =>
        {
            var parts = way.Split(' ');
            var route = new JsonObject { ["method"] = parts[0], ["path"] = parts[1] };
            if (parts.Length > 2)
                route["maxBytes"] = int.Parse(parts[2]);
            return (JsonNode)route;
        })]);
    }
}
