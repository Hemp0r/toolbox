namespace Toolbox.Web.Tests;

public sealed class PasswordGeneratorTests
{
    private const CharacterGroups All =
        CharacterGroups.Lower | CharacterGroups.Upper | CharacterGroups.Digits | CharacterGroups.Symbols;
    private const string Symbols = "!#$%&*+-=?@_.:,;()[]{}|";
    private const int Rounds = 1000;

    private static readonly string[] Words = ReadWords();

    private static string[] ReadWords()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("de-7776-v1.txt")
            ?? throw new InvalidOperationException("Die Wortliste fehlt.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static CharacterGroups GroupOf(char character) => character switch
    {
        >= 'a' and <= 'z' => CharacterGroups.Lower,
        >= 'A' and <= 'Z' => CharacterGroups.Upper,
        >= '0' and <= '9' => CharacterGroups.Digits,
        _ when Symbols.Contains(character) => CharacterGroups.Symbols,
        _ => throw new ArgumentOutOfRangeException(nameof(character), character, "Gehört zu keiner Gruppe."),
    };

    public static TheoryData<CharacterGroups> EveryChoice => [.. Enumerable.Range(1, 15).Select(n => (CharacterGroups)n)];

    [Theory]
    [MemberData(nameof(EveryChoice))]
    public void Password_has_every_chosen_group_and_no_other(CharacterGroups groups)
    {
        foreach (var length in new[] { PasswordGenerator.MinLength, 20, PasswordGenerator.MaxLength })
        {
            for (var round = 0; round < (length == PasswordGenerator.MinLength ? Rounds : 20); round++)
            {
                var password = PasswordGenerator.Password(length, groups, avoidAmbiguous: false).Text;

                Assert.Equal(length, password.Length);
                Assert.Equal(groups, password.Aggregate((CharacterGroups)0, (found, c) => found | GroupOf(c)));
            }
        }
    }

    [Fact]
    public void Every_character_occurs_unless_it_is_ambiguous()
    {
        var all = Enumerable.Range('a', 26).Concat(Enumerable.Range('A', 26)).Concat(Enumerable.Range('0', 10))
            .Select(c => (char)c).Concat(Symbols).Order().ToArray();

        Assert.Equal(all, Seen(avoidAmbiguous: false));
        Assert.Equal(all.Except("Il1|Oo0"), Seen(avoidAmbiguous: true));

        // 128.000 Zeichen: Dass eines von 85 zufällig fehlt, kommt praktisch nicht vor.
        static char[] Seen(bool avoidAmbiguous) => [.. Enumerable.Range(0, Rounds)
            .SelectMany(_ => PasswordGenerator.Password(PasswordGenerator.MaxLength, All, avoidAmbiguous).Text)
            .Distinct().Order()];
    }

    /// <summary>
    /// Wer fehlende Gruppen nachträglich einsetzt, macht deren Zeichen häufiger als die anderen. Bei Länge 8 mit
    /// kleinen Buchstaben und Ziffern fehlen Ziffern in 8 % der Fälle, der Unterschied ist also messbar.
    /// </summary>
    [Fact]
    public void All_passwords_are_equally_likely()
    {
        const int rounds = 40_000;
        const int length = PasswordGenerator.MinLength;
        var digits = Enumerable.Range(0, rounds).Sum(_ => PasswordGenerator
            .Password(length, CharacterGroups.Lower | CharacterGroups.Digits, avoidAmbiguous: false).Text.Count(char.IsDigit));

        // Mittlere Zahl der Ziffern, wenn alle erlaubten Passwörter gleich oft kommen.
        var p = 10 / 36.0;
        var valid = 1 - Math.Pow(1 - p, length) - Math.Pow(p, length);
        var expected = (length * p - length * Math.Pow(p, length)) / valid;
        Assert.InRange(digits / (double)rounds, expected - 0.04, expected + 0.04);
    }

    [Theory]
    [InlineData(PasswordGenerator.MinLength - 1, All)]
    [InlineData(PasswordGenerator.MaxLength + 1, All)]
    [InlineData(20, (CharacterGroups)0)]
    [InlineData(20, (CharacterGroups)16)]
    public void Impossible_passwords_are_refused(int length, CharacterGroups groups)
        => Assert.Throws<ArgumentOutOfRangeException>(() => PasswordGenerator.Password(length, groups, false));

    [Theory]
    [InlineData(PasswordGenerator.MinWords - 1)]
    [InlineData(PasswordGenerator.MaxWords + 1)]
    public void Impossible_passphrases_are_refused(int words)
        => Assert.Throws<ArgumentOutOfRangeException>(() => PasswordGenerator.Passphrase(words, "-", false, false));

    [Fact]
    public void Word_list_is_complete()
    {
        Assert.Equal(7776, Words.Length);
        Assert.Equal(7776, Words.Distinct().Count());
        Assert.All(Words, word => Assert.Matches("^[a-z]+$", word));
    }

    [Theory]
    [InlineData(4, "-")]
    [InlineData(6, " ")]
    [InlineData(10, "_")]
    public void Passphrase_consists_of_words_from_the_list(int count, string separator)
    {
        var words = PasswordGenerator.Passphrase(count, separator, capitalize: false, digit: false).Text.Split(separator);

        Assert.Equal(count, words.Length);
        Assert.All(words, word => Assert.Contains(word, Words));
    }

    [Fact]
    public void Passphrase_can_have_capitals()
    {
        var words = PasswordGenerator.Passphrase(6, ".", capitalize: true, digit: false).Text.Split('.');

        Assert.All(words, word =>
        {
            Assert.InRange(word[0], 'A', 'Z');
            Assert.Contains(char.ToLowerInvariant(word[0]) + word[1..], Words);
        });
    }

    [Fact]
    public void Digit_follows_any_of_the_words()
    {
        var positions = new HashSet<int>();
        var digits = new HashSet<char>();
        for (var round = 0; round < Rounds; round++)
        {
            var words = PasswordGenerator.Passphrase(4, "-", capitalize: false, digit: true).Text.Split('-');
            var position = Assert.Single(Enumerable.Range(0, 4), index => char.IsDigit(words[index][^1]));
            positions.Add(position);
            digits.Add(words[position][^1]);
            Assert.Contains(words[position][..^1], Words);
        }

        Assert.Equal(4, positions.Count);
        Assert.Equal(10, digits.Count);
    }

    [Theory]
    [InlineData(20, All, false, 128)]
    [InlineData(20, All, true, 125)]
    [InlineData(8, CharacterGroups.Digits, false, 26)]
    public void Password_strength_counts_length_and_characters(int length, CharacterGroups groups, bool avoid, int bits)
        => Assert.Equal(bits, PasswordGenerator.Password(length, groups, avoid).Bits);

    [Theory]
    [InlineData(6, false, false, 77)]
    // Große Anfangsbuchstaben sind bei jedem Wort gleich und machen das Raten nicht schwerer.
    [InlineData(6, true, false, 77)]
    [InlineData(6, false, true, 83)]
    public void Passphrase_strength_counts_words_and_digit(int words, bool capitalize, bool digit, int bits)
        => Assert.Equal(bits, PasswordGenerator.Passphrase(words, "-", capitalize, digit).Bits);
}
