using System.Globalization;
using Toolbox.Client;

namespace Toolbox.Web;

/// <summary>Was die Verwaltung über Module sagt.</summary>
public static class ModuleTexts
{
    public static string SwitchedOff => T($"The website, API and AI agents can then no longer reach it. The data stays.");

    public static string Unprotected =>
        T($"This server cannot isolate modules. A module can then read and change everything that Toolbox can.");

    /// <summary>Bei Paketen der Name aus dem Paket. Er stammt vom Autor und gehört deshalb in ein bdi.</summary>
    public static string Title(this ManagedModule module) => module.Package?.Name ?? ModuleNames.Title(module.Id);

    public static string State(this ManagedModule module)
        => !module.Rules.Enabled ? T($"off")
            : module.Pending ? T($"being set up")
            : module.Active ? T($"active") : T($"not running");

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
        return names.Count == 0 ? T($"nobody")
            : names.Count <= shown ? string.Join(", ", names)
            : T($"{string.Join(", ", names.Take(shown))} and {names.Count - shown} more");
    }

    public static string Text(this PackageSource source) => source switch
    {
        PackageSource.Image => T($"shipped with Toolbox"),
        PackageSource.Catalog => T($"Toolbox catalog"),
        _ => T($"uploaded"),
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
            .OrderBy(entry => entry.Name, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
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
    public static string Right(string right) => right == "network" ? T($"Network connections") : right;

    public static string Text(this InstallStep step) => step switch
    {
        InstallStep.Downloading => T($"Programs are being downloaded"),
        InstallStep.Waiting => T($"waiting for running requests"),
        InstallStep.BackingUp => T($"Data is being backed up"),
        InstallStep.Migrating => T($"Data is being converted"),
        InstallStep.Starting => T($"starting as a test"),
        _ => T($"being prepared"),
    };
}
