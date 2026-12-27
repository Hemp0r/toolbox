using System.Globalization;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="Address">null: der Katalog der Toolbox.</param>
/// <param name="Home">Der Server lag beim Eintragen im Heimnetz.</param>
/// <param name="FetchedAt">Wann die Quelle zuletzt geantwortet hat.</param>
/// <param name="Error">Warum sie zuletzt nicht zu erreichen war. Ihre Angebote sind dann die von davor.</param>
/// <param name="Problems">Je weggelassenem Eintrag ein Satz mit dem Grund.</param>
/// <param name="Offers">Die Namen aller Module dort, auch der schon installierten.</param>
public sealed record SourceView(
    string? Address, bool Home, Text Title, DateTimeOffset? FetchedAt, Text? Error, IReadOnlyList<Text> Problems, IReadOnlyList<Text> Offers);

/// <summary>Durch ID und Adresse eindeutig.</summary>
/// <param name="Address">null: aus dem Katalog der Toolbox.</param>
/// <param name="Version">null, wenn hier keine davon geht. Dann sagt <paramref name="Note"/>, warum.</param>
/// <param name="Installed">Die Version, die es ersetzt; null, wenn es keine ersetzt.</param>
public sealed record CatalogOffer(
    string Id, Text Name, Text Description, string? Address, string? Version, long Size, string? Installed, Text? Note);

/// <param name="Package">Geprüft und bereit zum Bestätigen; null, solange es lädt oder nach einem Fehler.</param>
public sealed record CatalogLoad(
    string Id, string? Address, string Version, long Received, long Size, Text? Error, PackagePreview? Package);

/// <param name="AllowCommunity">Ob Admins Adressen eintragen dürfen. Schon eingetragene stehen sonst trotzdem da.</param>
/// <param name="Offers">Neues und Updates, nach Namen. Was schon aktuell ist oder genauso im Image liegt, fehlt.</param>
/// <param name="Load">Das Paket, das sich gerade ein Admin ansieht.</param>
/// <param name="Error">Warum sich die eingetragenen Adressen nicht lesen lassen.</param>
public sealed record CatalogView(
    bool AllowCommunity, IReadOnlyList<SourceView> Sources, IReadOnlyList<CatalogOffer> Offers, CatalogLoad? Load, Text? Error);

/// <summary>Was die Seite „Module“ von den Quellen zeigt.</summary>
public sealed class CatalogViews(
    CatalogSources sources, CatalogPackages packages, PackageStore store, ModuleCatalog modules, PackageViews views, ModuleInstaller installer)
{
    public CatalogView Describe() => new(
        sources.AllowCommunity,
        [.. (sources.Toolbox is { } toolbox ? [toolbox] : Array.Empty<CatalogSource>()).Concat(sources.Community).Select(Describe)],
        [.. sources.Active.SelectMany(source => Offers(source, source.State.Index))
            .OrderBy(offer => offer.Name.ToString(), StringComparer.CurrentCultureIgnoreCase).ThenBy(offer => offer.Id, StringComparer.Ordinal)
            .ThenBy(offer => offer.Address, StringComparer.Ordinal)],
        packages.Current is { } load
            ? new CatalogLoad(
                load.Id, load.Source.Origin.Address, load.Entry.Version.ToString(), load.Received, load.Entry.Size, load.Error,
                load.Package is { } package ? views.Preview(package) : null)
            : null,
        sources.Error);

    public SourceView Describe(CatalogSource source)
    {
        var state = source.State;
        return new SourceView(
            source.Origin.Address, source.AtHome, source.Title, state.FetchedAt, state.Error, state.Index?.Problems ?? [],
            [.. state.Index?.Modules.Select(module => module.Name) ?? []]);
    }

    /// <param name="address">null: im Katalog der Toolbox.</param>
    /// <returns>Der Eintrag, den die Quelle gerade anbietet; null, wenn es ihn so nicht oder nicht mehr gibt.</returns>
    public (CatalogSource Source, CatalogVersion Entry)? Find(string id, string version, string? address)
    {
        if (sources.Active.FirstOrDefault(source => source.Origin.Address == address) is not { } source)
            return null;
        // Einmal lesen: Eine Abfrage kann die Liste jederzeit austauschen.
        var index = source.State.Index;
        return Offers(source, index).Any(offer => offer.Id == id && offer.Version == version)
            ? (source, BestOf(index!.Modules.First(module => module.Id == id))!) : null;
    }

    /// <summary>
    /// Für wie viele Module es ein Update gibt, aus dem Image oder einer Quelle. Eine Version, von der ein Admin zurückging,
    /// zählt nicht: Er weiß davon. Liest nur, was im Speicher liegt, denn jeder Aufruf der Webseite fragt danach.
    /// </summary>
    public int CountUpdates()
    {
        // Ein installiertes Modul hat höchstens eine Quelle, die es ersetzen darf.
        var offers = sources.Active.SelectMany(source => Offers(source, source.State.Index))
            .Where(offer => offer is { Installed: not null, Version: not null })
            .ToDictionary(offer => offer.Id, offer => Version.Parse(offer.Version!));
        return modules.Entries.Count(entry => entry.Installed is { } installed
            && (views.FindNews(installed)?.Manifest.Version, offers.GetValueOrDefault(entry.Id)) is var (image, listed)
            && (image > listed ? image : listed ?? image) is { } newest
            && !(installed.State?.SkippedVersion is { } skipped && newest <= Version.Parse(skipped)));
    }

    private IEnumerable<CatalogOffer> Offers(CatalogSource source, CatalogIndex? index)
    {
        var origin = source.Origin;
        foreach (var module in index?.Modules ?? [])
        {
            var entry = modules.Find(module.Id);
            var installed = entry?.Installed;
            // Fest im Kern eingebaut.
            if (entry is { Installed: null, Missing: false })
                continue;
            // Nicht lesbar: Das muss der Admin erst entfernen.
            if (installed is not null && installed.State?.Current is null)
                continue;
            if (installer.FindRefusal(module.Id, origin, installed?.Origin) is { } refusal)
            {
                yield return new CatalogOffer(module.Id, module.Name, module.Description, origin.Address, null, 0, null, refusal);
                continue;
            }

            // Was der Toolbox gehört, kommt nie aus einem fremden Repository. Hieße es später so, zählt weiter nur dieses.
            var image = !origin.IsToolbox ? null
                : store.Image.FirstOrDefault(package => package.Manifest.Id == module.Id)?.Manifest.Version;
            var current = installed is null ? null : Version.Parse(installed.State!.Current!.Version);
            var (best, note) = (BestOf(module), module.Missed(ContractVersion.Current, InstalledModules.Arch));
            if (best is not null && !IsNews(best.Version))
                best = null;
            if (note is not null && !IsNews(module.Versions[0].Version))
                note = null;
            if (best is not null || note is not null)
                yield return new CatalogOffer(
                    module.Id, module.Name, module.Description, origin.Address, best?.Version.ToString(), best?.Size ?? 0,
                    current?.ToString(), note);

            bool IsNews(Version version)
                // Ist das installierte beschädigt, repariert es dasselbe Paket, und das im Image ist ein anderes.
                => version == current && installed!.Manifest is null && (image is null || version > image || installed.Source == PackageSource.Catalog)
                    || (image is null || version > image) && (current is null || version > current);
        }
    }

    private static CatalogVersion? BestOf(CatalogModule module) => module.Best(ContractVersion.Current, InstalledModules.Arch);
}
