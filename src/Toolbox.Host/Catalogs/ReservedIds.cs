using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <summary>
/// IDs, die der Toolbox gehören: aus der letzten Liste ihres Katalogs und aus den Paketen im Image. So gilt der Schutz auch ohne
/// Internet.
/// </summary>
public sealed class ReservedIds(PackageStore store, CatalogSources sources)
{
    // Selbst gelesen: PackageStore.Image ist kurz nach dem Start noch leer.
    private readonly Lazy<HashSet<string>> _image = new(() => [.. store.ReadManifests().Select(package => package.Manifest.Id)]);

    public bool Contains(string id)
        => _image.Value.Contains(id) || sources.Toolbox?.State.Index?.Modules.Any(module => module.Id == id) == true;
}
