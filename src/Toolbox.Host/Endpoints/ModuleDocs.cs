using System.Net.Mime;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Endpoints;

/// <summary>Was die installierten Module über ihre API sagen, siehe <see cref="ApiDescription"/>. Weckt keines.</summary>
public static class ModuleDocs
{
    public static string AddressOf(InstalledModule module) => $"/openapi/modules/{module.Id}.json";

    public static void MapModuleDocs(this IEndpointRouteBuilder app)
        => app.MapGet("/openapi/modules/{id}.json", async (
                string id, HttpContext http, ICurrentUser user, ModuleAccess access, ModuleCatalog catalog, CancellationToken ct) =>
            {
                if ((await DescribedAsync(user, access, catalog, ct)).FirstOrDefault(module => module.Id == id) is not { } module)
                    return Results.NotFound();
                byte[] description;
                try
                {
                    description = await File.ReadAllBytesAsync(module.ApiFile, ct);
                }
                catch (IOException)
                {
                    // Gerade aktualisiert oder entfernt.
                    return Results.NotFound();
                }
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.Bytes(description, MediaTypeNames.Application.Json);
            })
            .RequireAuthorization(AuthSetup.SessionPolicy)
            .ExcludeFromDescription();

    /// <returns>Die Module, die dieser Nutzer benutzen darf und die sich beschrieben haben, nach Namen.</returns>
    public static async Task<IReadOnlyList<InstalledModule>> DescribedAsync(
        ICurrentUser user, ModuleAccess access, ModuleCatalog catalog, CancellationToken ct)
    {
        var usable = await access.UsableAsync(user.Id, ct);
        return
        [
            .. catalog.Entries.Where(entry => usable.Contains(entry.Id)).Select(entry => entry.Installed).OfType<InstalledModule>()
                .Where(module => module.Error is null && File.Exists(module.ApiFile))
                .OrderBy(module => module.Name.In(Languages.English), StringComparer.CurrentCultureIgnoreCase),
        ];
    }
}
