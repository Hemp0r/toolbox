using System.Text.Json.Serialization;
using Toolbox.Host.Catalogs;

namespace Toolbox.Host.Packages;

[JsonConverter(typeof(CamelCaseEnum<PackageSource>))]
public enum PackageSource
{
    /// <summary>Kam mit dem Image und ist so vertrauenswürdig wie der Kern.</summary>
    Image,
    Upload,

    /// <summary>Aus dem Katalog der Toolbox, gebaut aus demselben Quellcode wie das Image. Der Kern vertraut ihm genauso.</summary>
    Catalog,

    /// <summary>Aus einem fremden Repository, das ein Admin eingetragen hat.</summary>
    Community,
}

/// <summary>Von wem ein Paket ist. Nur dieselbe Herkunft darf ein Modul von sich aus ersetzen und seine Daten übernehmen.</summary>
/// <param name="Address">Nur bei Community, siehe <see cref="RepositoryAddress.Text"/>.</param>
public sealed record PackageOrigin(PackageSource Source, string? Address = null)
{
    public static PackageOrigin Image { get; } = new(PackageSource.Image);
    public static PackageOrigin Upload { get; } = new(PackageSource.Upload);
    public static PackageOrigin Catalog { get; } = new(PackageSource.Catalog);

    [JsonIgnore]
    public bool IsToolbox => Source is PackageSource.Image or PackageSource.Catalog;

    /// <summary>Image und Katalog sind dasselbe.</summary>
    public bool IsSameAs(PackageOrigin other) => IsToolbox && other.IsToolbox || this == other;

    /// <summary>
    /// Ob ein Paket dieser Herkunft ein installiertes Modul ersetzen darf. Ob seine ID der Toolbox gehört, sagt
    /// <see cref="ReservedIds"/>.
    /// </summary>
    public bool MayReplace(PackageOrigin installed)
        // Hochladen ist für den Betreiber da und durfte schon immer alles ersetzen.
        => Source == PackageSource.Upload || IsSameAs(installed) || IsToolbox && installed.Source == PackageSource.Upload;

    /// <summary>Ob es so in state.json stehen darf.</summary>
    internal bool IsValid()
    {
        if (Source != PackageSource.Community)
            return Address is null;
        try
        {
            return RepositoryAddress.Parse(Address).Text == Address;
        }
        catch (Abstractions.RejectedException)
        {
            return false;
        }
    }
}

/// <summary>Daten eines entfernten Moduls, die ein neues mit derselben ID bekäme.</summary>
/// <param name="From">null: unbekannt, denn früher merkte sich der Kern die Herkunft nicht.</param>
public sealed record TakenData(PackageOrigin? From);
