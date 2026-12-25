using System.Reflection;

namespace Toolbox.Web;

public static class PageStates
{
    /// <summary>
    /// Meldet jede Klasse mit <see cref="IPageState"/> an: unter sich selbst für ihre Seite und als IPageState für das
    /// Leeren beim Abmelden, beides mit derselben Instanz.
    /// </summary>
    public static IServiceCollection AddPageStates(this IServiceCollection services, Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IPageState))))
        {
            services.AddScoped(type);
            services.AddScoped(typeof(IPageState), provider => provider.GetRequiredService(type));
        }
        return services;
    }
}
