namespace Toolbox.Web;

/// <param name="Status">Der HTTP-Status; 0 ohne Antwort, -1 nach einem Abbruch.</param>
/// <param name="Metadata">null, wenn es nicht geklappt hat.</param>
public sealed record MetadataResult(int Status, string? Detail, MetadataInfo? Metadata);

/// <summary>Was die Toolbox in einem Bild gefunden hat; null heißt, es steht nicht darin.</summary>
/// <param name="Taken">Etwa "2026-08-14T18:42:00", mit Zeitzone nur, wenn sie im Bild steht.</param>
/// <param name="Other">Alles Übrige mit technischem Namen.</param>
/// <param name="OnlyFirstStays">Ob die Datei weitere Bilder enthält, die beim Speichern wegfallen.</param>
public sealed record MetadataInfo(
    string Format, int Width, int Height, string? Taken = null, string? Camera = null, string? Lens = null,
    string? Exposure = null, double? Latitude = null, double? Longitude = null, string? Software = null,
    string? Artist = null, string? Description = null, IReadOnlyList<MetadataEntry>? Other = null,
    bool OnlyFirstStays = false);

public sealed record MetadataEntry(string Name, string Value);
