using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Toolbox.Host.Packages;

/// <param name="Content">Prüfsumme des Inhalts, siehe <see cref="PackageContent"/>.</param>
/// <param name="Address">Nur bei Community.</param>
public sealed record InstalledVersion(string Version, PackageSource Source, string Content, string? Address = null)
{
    [JsonIgnore]
    public PackageOrigin Origin => new(Source, Address);

    /// <summary>Mit der Prüfsumme, denn aus dem Image kommt dieselbe Version immer wieder mit neuem Inhalt.</summary>
    [JsonIgnore]
    public string FolderName => $"{Version}-{Content[..12]}";
}

/// <summary>Was vor dem Umschalten mit den Daten geschah, also was bei einem Abbruch zurückzunehmen ist.</summary>
public enum DataBefore
{
    /// <summary>Es gab keine. Was jetzt da ist, gehört weg.</summary>
    None,

    /// <summary>Der Auftrag ändert sie nicht.</summary>
    Unchanged,

    /// <summary>Sie sind gesichert.</summary>
    Backup,
}

/// <summary>Steht nur während eines Auftrags da. Findet der Kern es beim Start, wurde er abgebrochen.</summary>
/// <param name="Backup">Dateiname der Sicherung, nur bei <see cref="DataBefore.Backup"/>.</param>
public sealed record PendingChange(InstalledVersion To, DataBefore Data, string? Backup);

/// <summary>Der Inhalt von state.json. Was hier als <paramref name="Current"/> steht, gilt; alles andere ist Rest oder Vorbereitung.</summary>
/// <param name="SkippedVersion">Davon ging ein Admin zurück. Von selbst kommt sie nicht wieder.</param>
/// <param name="Removed">Entfernt, die Daten sind noch da.</param>
/// <param name="RemovedFrom">Von wem es war, solange Daten da sind. Fehlt bei Modulen, die eine ältere Toolbox entfernt hat.</param>
public sealed partial record PackageState(
    InstalledVersion? Current, InstalledVersion? Previous, string? SkippedVersion, bool Removed, PendingChange? Pending,
    PackageOrigin? RemovedFrom = null)
{
    public const string FileName = "state.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <returns>null, wenn es die Datei nicht gibt.</returns>
    /// <exception cref="PackageException">Sie ist nicht lesbar.</exception>
    public static PackageState? Read(string moduleFolder)
    {
        PackageState? state;
        try
        {
            // Spätere Felder stören nicht: Der Kern schreibt die Datei selbst, vielleicht eine neuere Fassung.
            state = JsonSerializer.Deserialize<PackageState>(File.ReadAllBytes(Path.Combine(moduleFolder, FileName)), Json);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new PackageException(T($"{FileName} is not readable."), ex);
        }

        if (state is null || state is { Current: null, Removed: false, Pending: null })
            throw new PackageException(T($"{FileName} contains no version."));
        // Aus Version und Prüfsumme wird ein Pfad.
        foreach (var version in (InstalledVersion?[])[state.Current, state.Previous, state.Pending?.To])
            if (version is not null && !(ModuleManifest.IsVersion(version.Version) && IsHash(version.Content) && version.Origin.IsValid()))
                throw new PackageException(T($"{FileName} contains no valid version."));
        if (state.RemovedFrom?.IsValid() == false)
            throw new PackageException(T($"{FileName} contains no valid origin."));
        if (state.Pending is { To: null } or { Data: DataBefore.Backup, Backup: null })
            throw new PackageException(T($"In {FileName}, \"pending\" is incomplete."));
        return state;
    }

    /// <summary>Ganz oder gar nicht: Nach einem Abbruch steht entweder das Alte oder das Neue da.</summary>
    public void Write(string moduleFolder)
    {
        var file = Path.Combine(moduleFolder, FileName);
        var temporary = file + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, this, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static bool IsHash(string? text) => text is not null && ValidHash().IsMatch(text);

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex ValidHash();
}
