using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolbox.Host.Packages;

/// <summary>
/// Was der Betreiber unter Modules:Settings:&lt;id&gt; für ein Modul festlegt. Nur dort wird gelesen: Ein Modul namens "auth" bekäme
/// sonst Werte aus dem Abschnitt "Auth" des Kerns.
/// </summary>
public sealed partial class OperatorSettings(IConfiguration config)
{
    private const string Section = "Modules:Settings";

    // Die gab es, als "Dateien" noch im Kern lief.
    private static readonly (string Old, string? New)[] OldKeys =
        [("Days", "days"), ("MaxFileMegabytes", "maxFileMegabytes"), ("MaxUserMegabytes", "maxUserMegabytes"), ("Directory", null)];

    /// <returns>Alle Einstellungen des Moduls mit geltendem Wert, oder der Grund, warum es nicht laufen darf.</returns>
    public (IReadOnlyDictionary<string, long> Values, Text? Error) For(ModuleManifest manifest)
    {
        var values = new Dictionary<string, long>();
        foreach (var setting in manifest.Settings)
        {
            var key = $"{Section}:{manifest.Id}:{setting.Id}";
            var value = setting.Default;
            if (config[key] is { } text && !(WholeNumber().IsMatch(text)
                && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
                && value >= setting.Min && value <= setting.Max))
                return (new Dictionary<string, long>(),
                    T($"The setting \"{key}\" must be a whole number from {setting.Min} to {setting.Max}, not \"{ModulePackage.Printable(text)}\"."));
            values[setting.Id] = value;
        }
        return (values, null);
    }

    /// <summary>Für das Log: Einträge ohne passende Einstellung und alte Schlüssel "Dateien:…". Nennt nie einen Wert.</summary>
    /// <param name="installed">Einträge für andere Module bleiben ungenannt, vielleicht kommen die noch.</param>
    public IEnumerable<string> Warnings(IReadOnlyCollection<ModuleManifest> installed)
    {
        foreach (var manifest in installed)
            foreach (var (key, value) in config.GetSection($"{Section}:{manifest.Id}").AsEnumerable(makePathsRelative: true))
                if (value is not null && !manifest.Settings.Any(setting => setting.Id.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    yield return $"The module \"{manifest.Id}\" has no setting \"{Variable(key)}\", {Variable($"{Section}:{manifest.Id}:{key}")} has no effect";

        // Ohne das Paket gelten sie noch, oder es ist ohnehin niemand da, den sie betreffen.
        if (installed.All(manifest => manifest.Id != "dateien"))
            yield break;
        foreach (var (old, current) in OldKeys)
            if (config[$"Dateien:{old}"] is not null)
                yield return current is null
                    ? $"Dateien__{old} has no effect anymore, the files are in the data folder of the module"
                    : $"Dateien__{old} has no effect anymore, use {Variable($"{Section}:dateien:{current}")} instead";
    }

    /// <summary>So heißt der Schlüssel als Umgebungsvariable, also in compose.yml.</summary>
    private static string Variable(string key) => key.Replace(":", "__");

    // Strenger als TryParse, das auch Nullzeichen am Ende und "+" annimmt.
    [GeneratedRegex(@"^-?[0-9]+\z")]
    private static partial Regex WholeNumber();
}
