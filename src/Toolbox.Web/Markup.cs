using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace Toolbox.Web;

/// <summary>Übersetzte Sätze mit Elementen darin. Wo sie im Satz stehen, bestimmt die Übersetzung.</summary>
public static partial class Markup
{
    /// <summary>Wie <c>T($"…")</c>. Werte aus <see cref="Bdi"/>, <see cref="Code"/> und <see cref="Link"/> werden Elemente, alles andere Text.</summary>
    public static RenderFragment Rich(FormattableString english)
    {
        var values = english.GetArguments();
        // Steuerzeichen merken sich die Stelle, denn in Texten kommen sie nicht vor.
        var marked = values.Select((value, i) => value is RenderFragment ? $"\u0001{i}\u0001" : value).ToArray();
        var parts = Marker().Split(T(FormattableStringFactory.Create(english.Format, marked)));
        return builder =>
        {
            for (var i = 0; i < parts.Length; i++)
                if (i % 2 == 0)
                    builder.AddContent(2 * i, parts[i]);
                else
                    builder.AddContent(2 * i, (RenderFragment)values[int.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture)]!);
        };
    }

    /// <summary>Für alles, was ein Nutzer oder ein Autor geschrieben hat: Fremde Schreibrichtung bleibt darin.</summary>
    public static RenderFragment Bdi(string? text) => Element("bdi", text);

    public static RenderFragment Code(string text) => Element("code", text);

    public static RenderFragment Link(string address, string text) => builder =>
    {
        builder.OpenElement(0, "a");
        builder.AddAttribute(1, "href", address);
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    private static RenderFragment Element(string name, string? text) => builder =>
    {
        builder.OpenElement(0, name);
        builder.AddContent(1, text);
        builder.CloseElement();
    };

    [GeneratedRegex("\u0001([0-9]+)\u0001")]
    private static partial Regex Marker();
}
