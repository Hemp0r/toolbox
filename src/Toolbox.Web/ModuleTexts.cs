using System.Globalization;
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

    public static string Text(this PackageSource source) => source switch
    {
        PackageSource.Image => "mit der Toolbox geliefert",
        PackageSource.Catalog => "Katalog der Toolbox",
        _ => "hochgeladen",
    };

    /// <summary>Was sich installieren lässt, nach Namen. Je Modul nur die höchste Version, solange der Katalog erreichbar ist.</summary>
    /// <returns>Entweder ein Paket aus dem Image oder ein Angebot aus dem Katalog.</returns>
    public static IReadOnlyList<(PackagePreview? Image, CatalogOffer? Offer)> More(this ModuleOverview overview)
    {
        // Der Server nennt nur Angebote, die neuer sind als das Paket im Image.
        var offers = overview.Catalog?.Offers.Where(offer => offer.Installed is null).ToList() ?? [];
        var image = overview.Installable.Where(package => !offers.Any(offer => offer.Id == package.Id && overview.Replaces(offer))).ToList();
        offers.RemoveAll(offer => offer.Version is null && image.Any(package => package.Id == offer.Id));
        return [.. image.Select(package => (Name: package.Name, Row: ((PackagePreview?)package, (CatalogOffer?)null)))
            .Concat(offers.Select(offer => (offer.Name, Row: ((PackagePreview?)null, (CatalogOffer?)offer))))
            .OrderBy(entry => entry.Name, StringComparer.Create(CultureInfo.GetCultureInfo("de"), ignoreCase: true))
            .Select(entry => entry.Row)];
    }

    /// <summary>Was der Katalog zu einem installierten Modul sagt.</summary>
    public static CatalogOffer? OfferFor(this ModuleOverview overview, string id)
        => overview.Catalog?.Offers.FirstOrDefault(offer => offer.Id == id && offer.Installed is not null);

    /// <summary>Ob dieses Angebot das Paket aus dem Image ersetzt. Das liegt schon auf dem Server, also nicht, wenn der Katalog
    /// oder das neuere Paket gerade nicht zu haben ist.</summary>
    public static bool Replaces(this ModuleOverview overview, CatalogOffer offer)
    {
        var load = overview.Catalog?.Load is { } found && found.Id == offer.Id ? found : null;
        return offer.Version is not null && (load?.Package is not null || (overview.Catalog?.Error is null && load?.Error is null));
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
