using System.Collections.ObjectModel;
using System.Text.Json;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>Was der Kern einem Modul beim Start mitgibt, dazu das Nötige aus module.json.</summary>
/// <param name="DataVersion">null: Das Modul speichert nichts.</param>
/// <param name="Mode"><see cref="ModuleProtocol.ModeServe"/> oder <see cref="ModuleProtocol.ModeMigrate"/>.</param>
public sealed record ModuleSettings(
    string Id, string Version, int? DataVersion, string Mode, string Socket, string Secret, string DataFolder, string TempFolder)
{
    /// <summary>Alle Einstellungen aus module.json mit ihrem geltenden Wert.</summary>
    public IReadOnlyDictionary<string, long> Settings { get; init; } = ReadOnlyDictionary<string, long>.Empty;

    /// <summary>Unter welcher Adresse seine öffentlichen Wege erreichbar sind; null, wenn es keine gibt.</summary>
    public string? PublicUrl { get; init; }

    /// <summary>Liest die Umgebung und module.json neben der DLL.</summary>
    /// <exception cref="InvalidOperationException">Eine Angabe fehlt, also hat nicht die Toolbox das Programm gestartet.</exception>
    public static ModuleSettings Read()
    {
        // Zuerst die Umgebung: Fehlt sie, soll genau das die Meldung sein.
        var mode = Variable(ModuleProtocol.ModeVariable);
        var socket = Variable(ModuleProtocol.SocketVariable);
        var secret = Variable(ModuleProtocol.SecretVariable);
        var data = Variable(ModuleProtocol.DataVariable);
        var temp = Variable(ModuleProtocol.TempVariable);

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "module.json")));
        var root = manifest.RootElement;
        return new ModuleSettings(
            root.GetProperty("id").GetString()!,
            root.GetProperty("version").GetString()!,
            root.TryGetProperty("dataVersion", out var version) ? version.GetInt32() : null,
            mode, socket, secret, data, temp)
        {
            Settings = Environment.GetEnvironmentVariable(ModuleProtocol.SettingsVariable) is { Length: > 0 } settings
                ? JsonSerializer.Deserialize<Dictionary<string, long>>(settings)!
                : ReadOnlyDictionary<string, long>.Empty,
            PublicUrl = Environment.GetEnvironmentVariable(ModuleProtocol.PublicUrlVariable) is { Length: > 0 } url ? url : null,
        };
    }

    private static string Variable(string name)
        => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("This program is started by Toolbox only.");
}
