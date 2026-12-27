using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Endpoints;

/// <param name="Address">Wie im Browser, auf Wunsch mit #branch.</param>
public sealed record SourceRequest(string? Address);

/// <summary>Fremde Repositories eintragen und entfernen, nur für Admins im Browser.</summary>
public static class SourceEndpoints
{
    public static void MapSourceEndpoints(this IEndpointRouteBuilder app)
    {
        // Nicht /api/modules/sources: Ein Modul darf auch „sources“ heißen, und dessen Routen gingen sonst hierher.
        var admin = app.MapGroup("/api/modules/catalog").RequireAuthorization(AuthSetup.AdminPolicy).AnswerRejections();
        admin.MapPost("/sources", async (
            SourceRequest request, CatalogSources sources, CatalogViews views, ICurrentUser user, CancellationToken ct) =>
            Results.Ok(views.Describe(await sources.AddAsync(request.Address, new JobOwner(user.Name, user.Id), ct))));
        // Nicht DELETE: Dessen Inhalt werfen manche Proxys weg.
        admin.MapPost("/sources/remove", (SourceRequest request, CatalogSources sources, ICurrentUser user) =>
        {
            sources.Remove(request.Address, new JobOwner(user.Name, user.Id));
            return Results.NoContent();
        });
    }
}
