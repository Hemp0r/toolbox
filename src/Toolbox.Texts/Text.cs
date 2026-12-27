using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Texts;

/// <summary>
/// Ein Text für Nutzer, der seine Sprache erst bei der Ausgabe bekommt. Meldungen aus dem Hintergrund entstehen, bevor jemand
/// weiß, wer sie liest. Im Code steht Englisch, die Übersetzung in de.json des Projekts.
/// </summary>
[JsonConverter(typeof(TextConverter))]
public sealed class Text : IEquatable<Text>
{
    private readonly string _format;

    // null: _format ist schon der fertige Text.
    private readonly object?[]? _values;

    private readonly IReadOnlyDictionary<string, string> _translations;

    private Text(string format, object?[]? values, IReadOnlyDictionary<string, string>? translations = null)
    {
        _format = format;
        _values = values;
        _translations = translations ?? new Dictionary<string, string>();
    }

    /// <summary>Kurz <c>T($"…")</c>, siehe <see cref="Later"/>. Ohne Werte ist "$" trotzdem nötig, und geschweifte Klammern sind doppelt.</summary>
    /// <param name="english">Werte dürfen selbst ein <see cref="Text"/> sein.</param>
    public static Text Of(FormattableString english) => new(english.Format, english.GetArguments());

    /// <summary>Schon fertig, etwa weil ein Modul oder das Betriebssystem ihn schrieb.</summary>
    public static Text Verbatim(string text) => new(text, null);

    /// <summary>Bringt seine Übersetzungen selbst mit, etwa aus dem Paket eines Moduls.</summary>
    /// <param name="translations">Nach "de" usw. Was fehlt, gilt im Original.</param>
    public static Text Translated(string original, IReadOnlyDictionary<string, string> translations) => new(original, null, translations);

    /// <summary>Was die Ausnahme dem Nutzer sagt.</summary>
    public static Text From(Exception exception) => (exception as IExplained)?.Explanation ?? Verbatim(exception.Message);

    public string In(CultureInfo culture)
    {
        if (_values is null)
            return _translations.GetValueOrDefault(culture.Code(), _format);
        var values = Array.ConvertAll(_values, value => value is Text text ? text.In(culture) : value);
        return string.Format(culture, Translations.Find(_format, culture) ?? _format, values);
    }

    /// <summary>In der Sprache dessen, der gerade fragt.</summary>
    public override string ToString() => In(CultureInfo.CurrentUICulture);

    public bool Equals(Text? other)
        => other is not null && _format == other._format && (_values is null) == (other._values is null)
            && (_values ?? []).SequenceEqual(other._values ?? [])
            && _translations.Count == other._translations.Count && !_translations.Except(other._translations).Any();

    public override bool Equals(object? obj) => Equals(obj as Text);

    public static bool operator ==(Text? left, Text? right) => Equals(left, right);

    public static bool operator !=(Text? left, Text? right) => !Equals(left, right);

    public override int GetHashCode() => _format.GetHashCode(StringComparison.Ordinal);
}

/// <summary>Eine Ausnahme, deren Meldung für Nutzer gedacht ist.</summary>
public interface IExplained
{
    Text Explanation { get; }
}

/// <summary>Mit "using static": <c>T($"…")</c> ergibt einen <see cref="Text"/>. Für den Server und die Module.</summary>
public static class Later
{
    public static Text T(FormattableString english) => Text.Of(english);
}

/// <summary>Mit "using static": <c>T($"…")</c> ergibt gleich die Übersetzung. Für Programme mit genau einem Nutzer.</summary>
public static class Now
{
    public static string T(FormattableString english) => Text.Of(english).ToString();
}

/// <summary>Nach außen ist ein <see cref="Text"/> ein einfacher Text in der Sprache der Anfrage.</summary>
public sealed class TextConverter : JsonConverter<Text>
{
    public override Text? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetString() is { } text ? Text.Verbatim(text) : null;

    public override void Write(Utf8JsonWriter writer, Text value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
