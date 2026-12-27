using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Toolbox.Tests;

/// <summary>Zu jedem Text im Code gehört eine Übersetzung in de.json desselben Projekts, und kein deutscher Text steht mehr im Code.</summary>
public partial class TranslationTests
{
    private static readonly string Source = Path.Combine(FindRoot(), "src");

    public static TheoryData<string> Projects => [.. Directory.GetFiles(Source, "de.json", SearchOption.AllDirectories)
        .Where(IsSource).Select(file => Path.GetRelativePath(Source, Path.GetDirectoryName(file)!)).Order()];

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_text_is_translated(string project)
    {
        var folder = Path.Combine(Source, project);
        var german = Read(folder);
        var english = Files(folder).SelectMany(Texts).ToList();

        Assert.NotEmpty(english);
        Assert.Empty(english.Where(text => !german.ContainsKey(text.Key)).Select(text => $"{text.Place}: \"{text.Key}\" fehlt in de.json"));
        Assert.Empty(german.Keys.Except(english.Select(text => text.Key)).Select(key => $"\"{key}\" benutzt niemand mehr"));
        Assert.Empty(german.Where(entry => !Placeholders(entry.Value).IsSubsetOf(Placeholders(entry.Key))
            || !Placeholders(entry.Key).IsSubsetOf(Placeholders(entry.Value))).Select(entry => $"\"{entry.Key}\" hat andere Platzhalter"));
        // Doppelte Klammern in der Vorlage übersähe man leicht. Sie gehören in einen Wert.
        Assert.DoesNotContain(german, entry => (entry.Key + entry.Value).Contains("{{"));
    }

    /// <summary>Webseiten von Modulen übersetzen selbst, in texte.js neben der Seite.</summary>
    [Fact]
    public void Every_text_of_a_page_is_translated()
    {
        var pages = Directory.GetFiles(Source, "texte.js", SearchOption.AllDirectories).Where(IsSource).ToList();
        Assert.NotEmpty(pages);
        foreach (var page in pages)
        {
            var german = PageEntry().Matches(File.ReadAllText(page)).Select(match => (Key: match.Groups[1].Value, Value: match.Groups[2].Value)).ToList();
            var used = Directory.GetFiles(Path.GetDirectoryName(page)!).Where(file => file != page && Path.GetExtension(file) is ".js" or ".html")
                .SelectMany(file => PageText().Matches(File.ReadAllText(file)))
                .Select(match => match.Groups.Values.Skip(1).Single(group => group.Success).Value).ToHashSet();

            Assert.Equal(used.Order(), german.Select(entry => entry.Key).Order());
            Assert.All(german, entry => Assert.Equal(Placeholders(entry.Key), Placeholders(entry.Value)));
        }
    }

    /// <summary>Alle Projekte teilen sich im selben Programm eine Tabelle.</summary>
    [Fact]
    public void Same_text_has_the_same_translation_everywhere()
        => Assert.Empty(Projects.SelectMany(row => Read(Path.Combine(Source, row.Data))).GroupBy(entry => entry.Key)
            .Where(group => group.Select(entry => entry.Value).Distinct().Count() > 1).Select(group => group.Key));

    [Theory]
    [MemberData(nameof(Projects))]
    public void No_German_is_left_in_the_code(string project)
        => Assert.Empty(Files(Path.Combine(Source, project)).SelectMany(Literals).Where(text => German().IsMatch(text.Key))
            .Select(text => $"{text.Place}: {text.Key}"));

    /// <summary>In Skripten steht Deutsch nur als zweiter Wert von "say", hinter der Frage nach der Sprache und in texte.js.</summary>
    [Fact]
    public void No_German_is_left_in_the_scripts()
    {
        var scripts = Directory.GetFiles(Source, "*.js", SearchOption.AllDirectories)
            .Where(file => IsSource(file) && Path.GetFileName(file) != "texte.js" && !file.Contains("/lib/")).ToList();
        Assert.Contains(scripts, file => Path.GetFileName(file) == "frame.js");
        Assert.Empty(scripts.SelectMany(file => ScriptText().Matches(Translated().Replace(ScriptComment().Replace(File.ReadAllText(file), ""), ""))
            .Where(text => German().IsMatch(text.Value)).Select(text => $"{Path.GetFileName(file)}: {text.Value}")));
    }

    private static Dictionary<string, string> Read(string folder)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, "de.json")))!;

    private static HashSet<string> Placeholders(string text) => [.. Placeholder().Matches(text).Select(match => match.Groups[1].Value)];

    private static IEnumerable<string> Files(string folder)
        => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(file => IsSource(file) && Path.GetExtension(file) is ".cs" or ".razor" or ".axaml");

    private static bool IsSource(string file) => !file.Contains("/obj/") && !file.Contains("/bin/") && !file.Contains("/Migrations/");

    /// <summary>Was in T($"…") steht, so wie der Compiler die Vorlage bildet.</summary>
    private static IEnumerable<(string Place, string Key)> Texts(string file)
    {
        var code = File.ReadAllText(file);
        foreach (Match match in Call().Matches(code))
        {
            if (IsComment(code, match.Index))
                continue;
            var text = SyntaxFactory.ParseExpression(code[(match.Index + match.Length - 2)..], consumeFullText: false);
            yield return (Place(file, code, match.Index), Format(text.DescendantNodesAndSelf().OfType<InterpolatedStringExpressionSyntax>().First()));
        }
        foreach (Match match in Markup().Matches(code))
            yield return (Place(file, code, match.Index), match.Groups["text"].Value);
    }

    private static string Format(InterpolatedStringExpressionSyntax text)
    {
        var number = 0;
        return string.Concat(text.Contents.Select(part => part is InterpolatedStringTextSyntax plain
            ? plain.TextToken.ValueText
            : $"{{{number++}{((InterpolationSyntax)part).AlignmentClause}{((InterpolationSyntax)part).FormatClause}}}"));
    }

    private static IEnumerable<(string Place, string Key)> Literals(string file)
    {
        var code = File.ReadAllText(file);
        if (Path.GetExtension(file) == ".cs")
            return CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview)).GetRoot().DescendantTokens()
                .Where(token => token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.InterpolatedStringTextToken
                    or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken)
                .Select(token => (Place(file, code, token.SpanStart), token.ValueText));
        // In Razor und XAML ist alles Text, was kein Kommentar und keine CSS-Klasse ist.
        return Comment().Replace(code, match => new string('\n', match.Value.Count(c => c == '\n'))).Split('\n').Index()
            .Where(line => !line.Item.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Select(line => ($"{Path.GetFileName(file)}:{line.Index + 1}", line.Item));
    }

    private static bool IsComment(string code, int index)
        => code[(code.LastIndexOf('\n', index) + 1)..index].TrimStart().StartsWith("//", StringComparison.Ordinal);

    private static string Place(string file, string code, int index) => $"{Path.GetFileName(file)}:{code[..index].Count(c => c == '\n') + 1}";

    private static string FindRoot()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Toolbox.slnx")))
            folder = Path.GetDirectoryName(folder) ?? throw new InvalidOperationException("Der Quellcode fehlt.");
        return folder;
    }

    [GeneratedRegex(@"(?<![\w.])((?:Later\.)?T|Text\.Of|Rich)\(\$""")]
    private static partial Regex Call();

    [GeneratedRegex("^    '([^']+)': '([^']+)',", RegexOptions.Multiline)]
    private static partial Regex PageEntry();

    [GeneratedRegex(@"\bt\('([^']+)'|data-t>([^<]+)<|(?:placeholder|aria-label)=""([^""]+)""")]
    private static partial Regex PageText();

    [GeneratedRegex(@"\{l:T '(?<text>[^']*)'\}|^@attribute \[ToolPage\(""\w*"", ""(?<text>[^""]*)""", RegexOptions.Multiline)]
    private static partial Regex Markup();

    [GeneratedRegex(@"^\s*//[^\n]*|/\*.*?\*/", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ScriptComment();

    [GeneratedRegex(@"\bsay\(\s*('[^']*'|`[^`]*`),\s*('[^']*'|`[^`]*`)\)|=== 'de' \? (\{[^}]*\}|'[^']*')")]
    private static partial Regex Translated();

    [GeneratedRegex("'[^'\n]*'|`[^`]*`|\"[^\"\n]*\"")]
    private static partial Regex ScriptText();

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"@\*.*?\*@|\bclass=""[^""]*""|<!--.*?-->|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    // "Dateien:" ist der Name einer Einstellung, "Das|Die" und "Datei))" stehen in einem Muster für Meldungen des Servers, und „… steht in der Zeichentabelle für PDF.
    [GeneratedRegex(@"[äöüÄÖÜß]|„(?!…)|\b((?<![:|])(?i:der|die|das|den|dem|ist|sind|nicht|kein|keine|und|oder|ein|eine|einen|mit|von|zum|zur|auf|aus|beim|nur|noch|schon|gibt|sich|wird|wurde|werden|ohne|nach|fehlt|bitte|wie|dass|wenn|dein|deine|abgebrochen|fertig|unbekannt|niemand|alle|heute|gestern)|Datei(?!\)\) )|Dateien(?!:)|Modul|Seite|Seiten|Fehler)\b")]
    private static partial Regex German();
}
