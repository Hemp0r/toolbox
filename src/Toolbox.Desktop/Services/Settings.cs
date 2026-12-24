using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Desktop.Services;

/// <summary>Alles außer dem Token, denn das gehört in den Schlüsselbund.</summary>
/// <param name="Address">Nur Schema, Host und Port.</param>
public sealed record Settings(Uri Address, Hotkey Send, Hotkey Latest)
{
    /// <returns>null, wenn dorthin kein Token gehen darf: erlaubt sind https und http://localhost.</returns>
    public static Uri? ParseAddress(string? text)
        => Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.Host == "localhost")
                ? new Uri($"{uri.Scheme}://{uri.Authority}")
                : null;
}

/// <summary>Die Einstellungsdatei.</summary>
public sealed class SettingsStore(string directory)
{
    public string Path { get; } = System.IO.Path.Combine(directory, "settings.json");

    /// <returns>null, wenn es keine brauchbare Datei gibt; dann ist die App einzurichten.</returns>
    public Settings? Load()
    {
        try
        {
            // Auch die Adresse noch einmal prüfen: an sie geht das Token.
            return JsonSerializer.Deserialize(File.ReadAllBytes(Path), SettingsJson.Default.SettingsFile) is { } file
                && Settings.ParseAddress(file.Address) is { } address
                && Hotkey.Parse(file.Send) is { } send
                && Hotkey.Parse(file.Latest) is { } latest
                    ? new Settings(address, send, latest)
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <exception cref="IOException">Der Ordner oder die Datei ist nicht beschreibbar.</exception>
    public void Save(Settings settings)
    {
        var temporary = $"{Path}.neu";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(
                new SettingsFile(settings.Address.AbsoluteUri, settings.Send.ToString(), settings.Latest.ToString()),
                SettingsJson.Default.SettingsFile));
            // Erst fertig schreiben, dann ersetzen: ein Absturz hinterlässt keine halbe Datei.
            File.Move(temporary, Path, overwrite: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }
}

internal sealed record SettingsFile(string? Address, string? Send, string? Latest);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(SettingsFile))]
internal sealed partial class SettingsJson : JsonSerializerContext;
