using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Host.Packages;

/// <summary>In JSON steht der Name, klein geschrieben, und nie eine Zahl.</summary>
internal sealed class CamelCaseEnum<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where T : struct, Enum;
