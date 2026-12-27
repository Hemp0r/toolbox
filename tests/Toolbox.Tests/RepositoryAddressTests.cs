using System.Globalization;
using Toolbox.Abstractions;
using Toolbox.Host.Catalogs;

namespace Toolbox.Tests;

/// <summary>Was ein Admin als Adresse eintragen kann und was daraus wird.</summary>
public sealed class RepositoryAddressTests
{
    [Theory]
    [InlineData("https://github.com/berta/toolbox-wetter", "https://github.com/berta/toolbox-wetter", "https://github.com/berta/toolbox-wetter/raw/HEAD/toolbox.json")]
    [InlineData("  https://GitHub.com/berta/toolbox-wetter.git/ ", "https://github.com/berta/toolbox-wetter", "https://github.com/berta/toolbox-wetter/raw/HEAD/toolbox.json")]
    [InlineData("HTTPS://github.com:443/berta/Wetter//", "https://github.com/berta/Wetter", "https://github.com/berta/Wetter/raw/HEAD/toolbox.json")]
    [InlineData("https://github.com./berta/x.git.git", "https://github.com/berta/x", "https://github.com/berta/x/raw/HEAD/toolbox.json")]
    [InlineData("https://git.example.com:8443/a/b/c#dev/neu", "https://git.example.com:8443/a/b/c#dev/neu", "https://git.example.com:8443/a/b/c/raw/dev/neu/toolbox.json")]
    [InlineData("https://gıthub.com/berta/x", "https://xn--gthub-n4a.com/berta/x", "https://xn--gthub-n4a.com/berta/x/raw/HEAD/toolbox.json")]
    [InlineData("https://192.168.1.5:3000/berta/x", "https://192.168.1.5:3000/berta/x", "https://192.168.1.5:3000/berta/x/raw/HEAD/toolbox.json")]
    [InlineData("https://[FD00::1]:3000/berta/x", "https://[fd00::1]:3000/berta/x", "https://[fd00::1]:3000/berta/x/raw/HEAD/toolbox.json")]
    public void Address_is_normalized(string input, string text, string list)
    {
        var address = RepositoryAddress.Parse(input);
        Assert.Equal((text, list), (address.Text, address.List.AbsoluteUri));
        Normalized_address_stays_the_same_when_parsed_again(text);
    }

    [Theory]
    [InlineData("https://github.com/berta/toolbox-wetter")]
    [InlineData("https://xn--gthub-n4a.com/berta/x#main")]
    public void Normalized_address_stays_the_same_when_parsed_again(string text) => Assert.Equal(text, RepositoryAddress.Parse(text).Text);

    [Theory]
    [InlineData("git@github.com:berta/x.git", "Trage die Adresse mit https ein, so wie sie im Browser steht.")]
    [InlineData("ssh://git@github.com/berta/x", "Trage die Adresse mit https ein, so wie sie im Browser steht.")]
    [InlineData("http://github.com/berta/x", "Die Adresse muss mit https:// beginnen.")]
    [InlineData("github.com/berta/x", "Die Adresse muss mit https:// beginnen.")]
    [InlineData("https://berta:geheim@github.com/berta/x", "Name, Passwort und „?“ gehören nicht in die Adresse.")]
    [InlineData("https://github.com@example.com/x", "Name, Passwort und „?“ gehören nicht in die Adresse.")]
    [InlineData("https://github.com/berta/x?token=geheim", "Name, Passwort und „?“ gehören nicht in die Adresse.")]
    [InlineData(null, "Trage eine Adresse ein.")]
    [InlineData("  ", "Trage eine Adresse ein.")]
    [InlineData("https://github.com", "Es fehlt das Repository, etwa https://github.com/berta/toolbox-wetter.")]
    [InlineData("https://github.com//", "Es fehlt das Repository, etwa https://github.com/berta/toolbox-wetter.")]
    [InlineData("https://", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https:///berta/x", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/../b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/./b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a//b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/%2e%2e/b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/b\\c", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com\\a/b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://git%68ub.com/a/b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com:99999/a/b", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/b\u202Ec", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/b\nc", "Das ist keine gültige Adresse eines Repositorys.")]
    [InlineData("https://github.com/a/b#", "Hinter „#“ steht kein gültiger Branch.")]
    [InlineData("https://github.com/a/b#../x", "Hinter „#“ steht kein gültiger Branch.")]
    [InlineData("https://github.com/a/b#x#y", "Hinter „#“ steht kein gültiger Branch.")]
    public void Address_is_refused_with_a_reason(string? input, string reason)
    {
        var refused = Assert.Throws<RejectedException>(() => RepositoryAddress.Parse(input));
        Assert.Equal(400, refused.Status);
        Assert.Equal(reason, refused.Explanation.In(CultureInfo.GetCultureInfo("de")));
        Assert.DoesNotContain("geheim", refused.Explanation.In(CultureInfo.GetCultureInfo("en")));
    }

    [Fact]
    public void Address_has_at_most_300_characters()
    {
        var longest = "https://github.com/" + new string('a', 281);
        Assert.Equal(300, RepositoryAddress.Parse(longest).Text.Length);
        Assert.Contains("300", Assert.Throws<RejectedException>(() => RepositoryAddress.Parse(longest + "a")).Message);
    }
}
