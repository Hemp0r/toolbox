using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Was die Verwaltung über Module sagt.</summary>
public static class ModuleTexts
{
    public const string SwitchedOff = "Webseite, API und KI-Agenten erreichen es dann nicht mehr. Die Daten bleiben.";

    public const string Unprotected =
        "Dieser Server kann Module nicht abschotten. Ein Modul kann dann alles lesen und ändern, was die Toolbox kann.";

    /// <summary>Bei Paketen der Name aus dem Paket. Er stammt vom Autor und gehört deshalb in ein bdi.</summary>
    public static string Title(this ManagedModule module) => module.Package?.Name ?? ModuleNames.Title(module.Id);

    public static string State(this ManagedModule module)
        => !module.Rules.Enabled ? "abgeschaltet"
            : module.Pending ? "wird eingerichtet"
            : module.Active ? "aktiv" : "läuft nicht";

    /// <summary>Ob das Modul läuft, aber niemand hineinkommt. Ausgeschaltete Gruppen und Gesperrte zählen nicht.</summary>
    public static bool IsForNobody(this ModuleRules rules, ModuleOverview overview)
        => rules is { Enabled: true, Everyone: false }
            && !overview.Users.Any(user => !user.Disabled && rules.Users.Contains(user.Id))
            && (rules.Groups.Count == 0 || !overview.GroupsEnabled);

    /// <summary>Die ersten Namen, damit es in eine Zeile passt.</summary>
    public static string Summary(this ModuleOverview overview, IReadOnlyList<Guid> users, IReadOnlyList<string> groups)
    {
        const int shown = 3;
        List<string> names = [.. groups, .. overview.Users.Where(user => users.Contains(user.Id)).Select(user => user.Name)];
        return names.Count == 0 ? "niemand"
            : string.Join(", ", names.Take(shown)) + (names.Count > shown ? $" und {names.Count - shown} weitere" : "");
    }

    /// <param name="right">Aus module.json.</param>
    public static string Right(string right) => right == "network" ? "Verbindungen ins Netz" : right;

    public static string Text(this InstallStep step) => step switch
    {
        InstallStep.Downloading => "Programme werden geladen",
        InstallStep.Waiting => "wartet auf laufende Anfragen",
        InstallStep.BackingUp => "Daten werden gesichert",
        InstallStep.Migrating => "Daten werden umgestellt",
        InstallStep.Starting => "wird zur Probe gestartet",
        _ => "wird vorbereitet",
    };
}
