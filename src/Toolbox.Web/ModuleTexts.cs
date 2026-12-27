using System.Globalization;
using Microsoft.AspNetCore.Components;
using Toolbox.Client;
using static Toolbox.Web.Markup;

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
        PackageSource.Community => T($"Community"),
        _ => T($"uploaded"),
    };

    /// <summary>Ohne https://, denn etwas anderes gibt es nicht. Nie gekürzt: Daran erkennt der Admin, wem er vertraut.</summary>
    public static string Short(string address) => address.StartsWith("https://", StringComparison.Ordinal) ? address[8..] : address;

    public static RenderFragment Origin(PackageSource source, string? address)
        => address is null ? builder => builder.AddContent(0, source.Text()) : Rich($"Community · {Bdi(Short(address))}");

    /// <summary>Von wem die Daten sind, passend zu „Takes over the data of … from“.</summary>
    public static RenderFragment Taken(PackageOrigin? from) => from switch
    {
        null => Rich($"an unknown source"),
        { Address: { } address } => Bdi(Short(address)),
        { Source: PackageSource.Upload } => Rich($"an uploaded package"),
        _ => Rich($"Toolbox itself"),
    };

    /// <summary>Was sich installieren lässt, nach Namen. Aus Image und Katalog je Modul nur die höchste Version,
    /// solange der Katalog erreichbar ist. Fremde Repositories stehen immer für sich.</summary>
    /// <returns>Entweder ein Paket aus dem Image oder ein Angebot aus einer Quelle.</returns>
    public static IReadOnlyList<(PackagePreview? Image, CatalogOffer? Offer)> More(this ModuleOverview overview)
    {
        // Der Server nennt nur Angebote, die neuer sind als das Paket im Image.
        var offers = overview.Catalog.Offers.Where(offer => offer.Installed is null).ToList();
        var image = overview.Installable.Where(package => !offers.Any(offer => offer.Address is null && offer.Id == package.Id && overview.Replaces(offer))).ToList();
        offers.RemoveAll(offer => offer is { Address: null, Version: null } && image.Any(package => package.Id == offer.Id));
        return [.. image.Select(package => (Name: package.Name, Row: ((PackagePreview?)package, (CatalogOffer?)null)))
            .Concat(offers.Select(offer => (offer.Name, Row: ((PackagePreview?)null, (CatalogOffer?)offer))))
            .OrderBy(entry => entry.Name, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
            .Select(entry => entry.Row)];
    }

    /// <summary>Was seine Quelle zu einem installierten Modul sagt.</summary>
    public static CatalogOffer? OfferFor(this ModuleOverview overview, string id)
        => overview.Catalog.Offers.FirstOrDefault(offer => offer.Id == id && offer.Installed is not null);

    /// <summary>Ob dieses Angebot das Paket aus dem Image ersetzt. Das liegt schon auf dem Server, also nicht, wenn der Katalog
    /// oder das neuere Paket gerade nicht zu haben ist.</summary>
    public static bool Replaces(this ModuleOverview overview, CatalogOffer offer)
    {
        var load = overview.LoadOf(offer);
        var error = overview.Catalog.Sources.FirstOrDefault(source => source.Address == offer.Address)?.Error ?? load?.Error;
        return offer.Version is not null && (load?.Package is not null || error is null);
    }

    /// <summary>Was gerade zu genau diesem Angebot geladen wird. Dieselbe ID kann es aus mehreren Quellen geben.</summary>
    public static CatalogLoad? LoadOf(this ModuleOverview overview, CatalogOffer offer)
        => overview.Catalog.Load is { } load && load.Id == offer.Id && load.Address == offer.Address ? load : null;

    /// <param name="right">Aus module.json.</param>
    public static string Right(string right) => right switch
    {
        "network" => T($"Network connections"),
        "public" => T($"Can be reached without signing in"),
        _ => right,
    };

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
