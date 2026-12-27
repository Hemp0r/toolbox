using System.Security.Cryptography;

namespace Toolbox.Web;

[Flags]
public enum CharacterGroups
{
    Lower = 1,
    Upper = 2,
    Digits = 4,
    Symbols = 8,
}

/// <param name="Bits">Wie viele Möglichkeiten ein Angreifer durchprobieren müsste, als Zweierpotenz und abgerundet.</param>
public sealed record Secret(string Text, int Bits);

/// <summary>Würfelt Passwörter und Passphrasen. Der Zufall kommt im Browser aus dessen Web Crypto.</summary>
public static class PasswordGenerator
{
    public const int MinLength = 8, MaxLength = 128, MinWords = 4, MaxWords = 10;

    private const string Ambiguous = "Il1|Oo0";

    private static readonly (CharacterGroups Group, string Characters)[] Groups =
    [
        (CharacterGroups.Lower, "abcdefghijklmnopqrstuvwxyz"),
        (CharacterGroups.Upper, "ABCDEFGHIJKLMNOPQRSTUVWXYZ"),
        (CharacterGroups.Digits, "0123456789"),
        (CharacterGroups.Symbols, "!#$%&*+-=?@_.:,;()[]{}|"),
    ];

    // Erst bei der ersten Passphrase lesen.
    private static readonly Lazy<string[]> Words = new(ReadWords);

    public static Secret Password(int length, CharacterGroups groups, bool avoidAmbiguous)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, MinLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaxLength);
        string[] chosen =
        [
            .. Groups.Where(g => groups.HasFlag(g.Group))
                .Select(g => avoidAmbiguous ? string.Concat(g.Characters.Except(Ambiguous)) : g.Characters),
        ];
        if (chosen.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(groups), groups, "At least one group of characters is needed.");

        var characters = string.Concat(chosen);
        string password;
        // Fehlt eine Gruppe, noch einmal ganz von vorn: Einzelne Stellen zu ersetzen, machte manche Passwörter
        // wahrscheinlicher als andere.
        do
            password = new string(RandomNumberGenerator.GetItems<char>(characters, length));
        while (!chosen.All(group => password.AsSpan().ContainsAny(group)));
        return new Secret(password, (int)(length * Math.Log2(characters.Length)));
    }

    public static Secret Passphrase(int words, string separator, bool capitalize, bool digit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(words, MinWords);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(words, MaxWords);

        var chosen = RandomNumberGenerator.GetItems<string>(Words.Value, words);
        if (capitalize)
            chosen = [.. chosen.Select(word => char.ToUpperInvariant(word[0]) + word[1..])];
        var bits = words * Math.Log2(Words.Value.Length);
        if (digit)
        {
            chosen[RandomNumberGenerator.GetInt32(words)] += RandomNumberGenerator.GetInt32(10);
            bits += Math.Log2(10 * words);
        }
        return new Secret(string.Join(separator, chosen), (int)bits);
    }

    private static string[] ReadWords()
    {
        using var stream = typeof(PasswordGenerator).Assembly.GetManifestResourceStream("de-7776-v1.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }
}
