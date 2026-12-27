using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>Beschreibt die Werkzeuge eines Moduls und führt sie aus, mit denselben Regeln wie der Kern.</summary>
internal sealed class ModuleToolRunner
{
    // Wie im Kern: Umlaute bleiben lesbar, das Ergebnis landet nie in HTML.
    private static readonly JsonSerializerOptions Json = new(AIJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private readonly Dictionary<string, AIFunction> _functions;
    private readonly ILogger<ModuleToolRunner> _logger;

    public ModuleToolRunner(ModuleTools tools, IServiceProviderIsService isService, ILogger<ModuleToolRunner> logger)
    {
        _logger = logger;
        // ToDictionary scheitert an doppelten Namen, dann startet das Modul nicht.
        _functions = tools.All.ToDictionary(tool => tool.Name, tool => Create(tool, isService));
        Infos = [.. tools.All.Select(tool => new ModuleToolInfo(
            tool.Name, tool.Description, tool.Writes, tool.Destructive, _functions[tool.Name].JsonSchema))];
    }

    public IReadOnlyList<ModuleToolInfo> Infos { get; }

    public async Task<IResult> RunAsync(string name, HttpContext http)
    {
        if (!_functions.TryGetValue(name, out var function))
            return Results.Problem(detail: T($"This tool does not exist.").ToString(), statusCode: StatusCodes.Status404NotFound);

        try
        {
            var arguments = await JsonSerializer.DeserializeAsync<Dictionary<string, object?>>(
                http.Request.Body, Json, http.RequestAborted) ?? [];
            var result = await function.InvokeAsync(
                new AIFunctionArguments(arguments) { Services = http.RequestServices }, http.RequestAborted);
            return result is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }
                ? Results.NoContent()
                : Results.Json(result, Json);
        }
        catch (RejectedException ex)
        {
            return ex.ToProblem();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Ohne die Meldung, sie kann Teile des Inhalts nennen.
            _logger.LogWarning("Tool {Tool}: invalid arguments ({Type})", name, ex.GetType().Name);
            return Results.Problem(
                detail: T($"Invalid arguments. The schema of the tool is expected.").ToString(),
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static AIFunction Create(ModuleTool tool, IServiceProviderIsService isService)
        => AIFunctionFactory.Create(tool.Handler, new AIFunctionFactoryOptions
        {
            Name = tool.Name,
            Description = tool.Description,
            SerializerOptions = Json,
            // Dienste kommen vom Modul und dürfen nicht als Parameter für den Agenten erscheinen.
            ConfigureParameterBinding = parameter => isService.IsService(parameter.ParameterType)
                ? new AIFunctionFactoryOptions.ParameterBindingOptions { ExcludeFromSchema = true, BindParameter = Service }
                : default,
        });

    private static object? Service(ParameterInfo parameter, AIFunctionArguments arguments)
        => arguments.Services!.GetRequiredService(parameter.ParameterType);
}
