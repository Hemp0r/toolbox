namespace Toolbox.Host.Modules;

/// <summary>Steht an jeder Route eines Moduls.</summary>
/// <param name="Isolated">Das Modul läuft im eigenen Prozess. Seinen Antworten traut der Kern nicht.</param>
public sealed record ModuleRoute(string ModuleId, bool Isolated = false);

public static class ModuleSwitch
{
    /// <summary>
    /// Antwortet für abgeschaltete Module mit 404. Gehört zwischen Anmeldung und Zugriffsprüfung: Ohne Anmeldung
    /// bleibt es bei 401, und ein Filter an der Route käme erst nach dem 403 und nach dem Lesen des Bodys.
    /// </summary>
    public static IApplicationBuilder UseModuleSwitch(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ModuleRoute>() is { } route
            && context.User.Identity is { IsAuthenticated: true }
            && (await context.RequestServices.GetRequiredService<ModuleStates>().DisabledAsync(context.RequestAborted))
                .Contains(route.ModuleId))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next(context);
    });
}
