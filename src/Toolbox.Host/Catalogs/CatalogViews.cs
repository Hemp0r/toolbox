using System.Globalization;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="Version">null, wenn hier keine davon läuft. Dann sagt <paramref name="Note"/>, warum.</param>
/// <param name="Installed">Die Version, die es ersetzt; null, wenn das Modul nicht installiert ist.</param>
public sealed record CatalogOffer(
    string Id, Text Name, Text Description, string? Version, long Size, string? Installed, Text? Note);

/// <param name="Package">Geprüft und bereit zum Bestätigen; null, solange es lädt oder nach einem Fehler.</param>
public sealed record CatalogLoad(string Id, string Version, long Received, long Size, Text? Error, PackagePreview? Package);

/// <param name="FetchedAt">Wann der Katalog zuletzt geantwortet hat.</param>
/// <param name="Offers">Neues und Updates, nach Namen. Was schon aktuell ist oder genauso im Image liegt, fehlt.</param>
/// <param name="Load">Das Paket, das sich gerade ein Admin ansieht.</param>
public sealed record CatalogView(
    DateTimeOffset? FetchedAt, Text? Error, IReadOnlyList<Text> Problems, IReadOnlyList<CatalogOffer> Offers, CatalogLoad? Load);

/// <summary>Was die Seite „Module“ vom Katalog zeigt.</summary>
public sealed class CatalogViews(
    CatalogSources sources, CatalogPackages packages, PackageStore store, ModuleCatalog modules, PackageViews views)
{
    /// <returns>null, wenn der Katalog ausgeschaltet ist.</returns>
    public CatalogView? Describe()
    {
        if (sources.Toolbox is not { } source)
            return null;
        var state = source.State;
        return new CatalogView(
            state.FetchedAt, state.Error, state.Index?.Problems ?? [],
            [.. Offers(state.Index).OrderBy(offer => offer.Name.ToString(), StringComparer.CurrentCultureIgnoreCase).ThenBy(offer => offer.Id, StringComparer.Ordinal)],
            packages.Current is { } load
                ? new CatalogLoad(load.Id, load.Entry.Version.ToString(), load.Received, load.Entry.Size, load.Error,
                    load.Package is { } package ? views.Preview(package) : null)
                : null);
    }

    /// <returns>Der Eintrag, den der Katalog gerade anbietet; null, wenn es ihn so nicht oder nicht mehr gibt.</returns>
    public CatalogVersion? Find(string id, string version)
    {
        // Einmal lesen: Eine Abfrage kann die Liste jederzeit austauschen.
        var index = sources.Toolbox?.State.Index;
        return Offers(index).Any(offer => offer.Id == id && offer.Version == version)
            ? BestOf(index!.Modules.First(module => module.Id == id)) : null;
    }

    /// <summary>
    /// Für wie viele Module es ein Update gibt, aus dem Image oder dem Katalog. Eine Version, von der ein Admin zurückging,
    /// zählt nicht: Er weiß davon. Liest nur, was im Speicher liegt, denn jeder Aufruf der Webseite fragt danach.
    /// </summary>
    public int CountUpdates()
    {
        var offers = sources.Toolbox is { } source ? Offers(source.State.Index).Where(offer => offer is { Installed: not null, Version: not null })
            .ToDictionary(offer => offer.Id, offer => Version.Parse(offer.Version!)) : [];
        return modules.Entries.Count(entry => entry.Installed is { } installed
            && (views.FindNews(installed)?.Manifest.Version, offers.GetValueOrDefault(entry.Id)) is var (image, listed)
            && (image > listed ? image : listed ?? image) is { } newest
            && !(installed.State?.SkippedVersion is { } skipped && newest <= Version.Parse(skipped)));
    }

    private IEnumerable<CatalogOffer> Offers(CatalogIndex? index)
    {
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

            var image = store.Image.FirstOrDefault(package => package.Manifest.Id == module.Id)?.Manifest.Version;
            var current = installed is null ? null : Version.Parse(installed.State!.Current!.Version);
            var (best, note) = (BestOf(module), module.Missed(ContractVersion.Current, InstalledModules.Arch));
            if (best is not null && !IsNews(best.Version))
                best = null;
            if (note is not null && !IsNews(module.Versions[0].Version))
                note = null;
            if (best is not null || note is not null)
                yield return new CatalogOffer(
                    module.Id, module.Name, module.Description, best?.Version.ToString(), best?.Size ?? 0, current?.ToString(), note);

            bool IsNews(Version version)
                // Ist das installierte beschädigt, repariert es dasselbe Paket, und das im Image ist ein anderes.
                => version == current && installed!.Manifest is null && (image is null || version > image || installed.Source == PackageSource.Catalog)
                    || (image is null || version > image) && (current is null || version > current);
        }
    }

    private static CatalogVersion? BestOf(CatalogModule module) => module.Best(ContractVersion.Current, InstalledModules.Arch);
}
