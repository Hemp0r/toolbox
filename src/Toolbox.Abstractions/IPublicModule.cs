using Microsoft.AspNetCore.Routing;

namespace Toolbox.Abstractions;

/// <summary>
/// Freiwillig neben <see cref="IModule"/>: Routen, die jeder ohne Anmeldung aufrufen kann. Es gibt sie nur am
/// öffentlichen Port und nur, wenn eine öffentliche Adresse eingestellt ist.
/// </summary>
public interface IPublicModule
{
    /// <param name="group">
    /// Beginnt bei "/", ohne die Modul-ID. Ein Weg, den schon ein anderes Modul anmeldet, macht dieses inaktiv.
    /// </param>
    void MapPublicEndpoints(RouteGroupBuilder group);
}
