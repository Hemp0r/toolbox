using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Toolbox.Texts;

/// <summary>Die deutschen Texte aller geladenen Projekte.</summary>
public static class Translations
{
    public const string FileName = "de.json";

    private static readonly Lock Loading = new();
    private static readonly List<Assembly> Waiting = [];
    private static FrozenDictionary<string, string> _german = FrozenDictionary<string, string>.Empty;
    private static volatile bool _waiting;

    /// <summary>Ruft jedes Projekt mit einer de.json selbst auf, siehe src/Toolbox.Texts/Register.cs.</summary>
    public static void Add(Assembly assembly)
    {
        lock (Loading)
        {
            Waiting.Add(assembly);
            _waiting = true;
        }
    }

    /// <returns>null: Es bleibt bei Englisch.</returns>
    internal static string? Find(string english, CultureInfo culture)
    {
        if (culture.TwoLetterISOLanguageName != "de")
            return null;
        // Erst beim ersten deutschen Leser: Die Webseite soll auf Englisch nichts davon lesen müssen.
        if (_waiting)
            Load();
        return _german.GetValueOrDefault(english);
    }

    private static void Load()
    {
        lock (Loading)
        {
            if (!_waiting)
                return;
            var all = new Dictionary<string, string>(_german);
            foreach (var assembly in Waiting)
            {
                using var stream = assembly.GetManifestResourceStream(FileName)
                    ?? throw new InvalidOperationException($"In {assembly.GetName().Name} fehlt {FileName}.");
                using var document = JsonDocument.Parse(stream);
                foreach (var entry in document.RootElement.EnumerateObject())
                    all[entry.Name] = entry.Value.GetString()!;
            }
            Waiting.Clear();
            Volatile.Write(ref _german, all.ToFrozenDictionary(StringComparer.Ordinal));
            _waiting = false;
        }
    }
}
