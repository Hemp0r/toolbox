using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Desktop.Services;

/// <summary>Alles außer dem Token, denn das gehört in den Schlüsselbund.</summary>
/// <param name="Address">Nur Schema, Host und Port.</param>
/// <param name="Account">Der Name des Nutzers, dem das Token gehört, wie er beim Verbinden hieß.</param>
public sealed record Settings(Uri Address, Hotkey Send, Hotkey Latest, string? Account = null)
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
            if (JsonSerializer.Deserialize(File.ReadAllBytes(Path), SettingsJson.Default.SettingsFile) is not { } file
                || Settings.ParseAddress(file.Address) is not { } address)
                return null;
            var latest = Hotkey.Parse(file.Latest);
            var send = Hotkey.Parse(file.Send) ?? Unused(Hotkey.DefaultSend, Hotkey.DefaultLatest, latest);
            return new Settings(
                address, send, latest ?? Unused(Hotkey.DefaultLatest, Hotkey.DefaultSend, send), file.Account);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Anstelle einer Kombination, die nicht (mehr) erlaubt ist.
    private static Hotkey Unused(Hotkey suggestion, Hotkey alternative, Hotkey? other)
        => suggestion == other ? alternative : suggestion;

    /// <exception cref="IOException">Der Ordner oder die Datei ist nicht beschreibbar.</exception>
    public void Save(Settings settings)
    {
        var temporary = $"{Path}.neu";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(
                new SettingsFile(
                    settings.Address.AbsoluteUri, settings.Send.ToString(), settings.Latest.ToString(), settings.Account),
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

internal sealed record SettingsFile(string? Address, string? Send, string? Latest, string? Account);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(SettingsFile))]
internal sealed partial class SettingsJson : JsonSerializerContext;
