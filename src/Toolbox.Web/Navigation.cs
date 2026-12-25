using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace Toolbox.Web;

/// <param name="Path">Ohne Schrägstrich am Anfang, denn Links gelten ab der Basisadresse.</param>
public sealed record ToolLink(string Path, string Tab);

/// <summary>Leiste und Reiter, gelesen aus den Seiten mit <see cref="ToolPageAttribute"/>.</summary>
public sealed partial class Navigation
{
    private readonly Dictionary<string, IReadOnlyList<ToolLink>> _tools = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="pages">Darf auch andere Klassen enthalten.</param>
    /// <exception cref="InvalidOperationException">Eine Seite wäre nicht erreichbar.</exception>
    public Navigation(IEnumerable<Type> pages)
    {
        var tools =
            from type in pages
            let page = type.GetCustomAttribute<ToolPageAttribute>()
            where page is not null
            orderby page.Order, page.Tab
            group (Type: type, Link: new ToolLink(PathOf(type, page), page.Tab)) by page.Area;
        foreach (var area in tools)
        {
            // Der Router bräche sonst bei jeder Adresse ab.
            if (area.GroupBy(tool => tool.Link.Path).FirstOrDefault(same => same.Count() > 1) is { } twice)
                throw Broken(twice.First().Type, $"„/{twice.Key}“ gehört schon zur Seite {twice.Last().Type.Name}");
            if (!area.Any(tool => tool.Link.Path == area.Key))
                throw Broken(area.First().Type, $"im Bereich „{area.Key}“ hat keine Seite die Adresse „/{area.Key}“");
            _tools.Add(area.Key, [.. area.Select(tool => tool.Link)]);
        }
        Areas = [.. Web.Areas.All.Where(area => _tools.ContainsKey(area.Path))];
    }

    /// <summary>Die Bereiche, die es schon gibt.</summary>
    public IReadOnlyList<Area> Areas { get; }

    /// <summary>Der Bereich zu einer Adresse, null außerhalb aller Bereiche.</summary>
    public Area? AreaAt(string relativePath)
        => Areas.FirstOrDefault(area => area.Path.Equals(FirstPart(relativePath), StringComparison.OrdinalIgnoreCase));

    /// <summary>Die Reiter zu einer Adresse; leer, wenn der Bereich nur eine Seite hat.</summary>
    public IReadOnlyList<ToolLink> Tabs(string relativePath)
        => _tools.TryGetValue(FirstPart(relativePath), out var tools) && tools.Count > 1 ? tools : [];

    private static string FirstPart(string relativePath)
        => relativePath.IndexOfAny(['/', '?', '#']) is >= 0 and var end ? relativePath[..end] : relativePath;

    // Der Kern liefert nur "/bereich" und "/bereich/werkzeug" aus. Alles andere ginge per Klick, nach dem Neuladen
    // käme aber 404.
    private static string PathOf(Type type, ToolPageAttribute page)
    {
        if (!Web.Areas.All.Any(area => area.Path == page.Area))
            throw Broken(type, $"den Bereich „{page.Area}“ gibt es in Areas.cs nicht");
        if (type.GetCustomAttributes<RouteAttribute>().ToList() is not [var route])
            throw Broken(type, "sie braucht genau eine Adresse");
        var path = route.Template.TrimStart('/');
        if (path != page.Area && (page.Area.Length == 0 || !path.StartsWith($"{page.Area}/", StringComparison.Ordinal)
            || !ToolName().IsMatch(path[(page.Area.Length + 1)..])))
            throw Broken(type, $"„{route.Template}“ ist nicht „/{page.Area}“ und auch keine Adresse direkt darunter");
        return path;
    }

    private static InvalidOperationException Broken(Type type, string reason)
        => new($"Die Seite {type.Name} passt nicht in die Navigation: {reason}.");

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ToolName();
}
