using System.Text.RegularExpressions;
using Toolbox.Abstractions;

namespace Toolbox.Host.Catalogs;

/// <summary>Die Adresse eines Repositorys, wie sie im Browser steht, auf Wunsch mit #branch.</summary>
/// <param name="Text">So steht sie überall. Dieselbe Quelle hat immer denselben Text.</param>
/// <param name="List">Wo dort die toolbox.json liegt.</param>
public sealed partial record RepositoryAddress(string Text, Uri List)
{
    private const int MaxLength = 300;
    private const string Scheme = "https://";

    /// <remarks>Geprüft wird die Eingabe selbst: <see cref="Uri"/> löst ".." still auf und macht aus "\" ein "/".</remarks>
    /// <exception cref="RejectedException">Mit dem Grund für den Admin, ohne die Eingabe zu wiederholen.</exception>
    public static RepositoryAddress Parse(string? input)
    {
        var text = input?.Trim() ?? "";
        if (text.Length == 0)
            throw new RejectedException(T($"Enter an address."));
        if (text.Length > MaxLength)
            throw TooLong();
        if (text.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) || !text.Contains("://") && text.Contains('@'))
            throw new RejectedException(T($"Enter the address with https, as it appears in the browser."));
        if (!text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            throw new RejectedException(T($"The address must start with https://."));
        var (address, branch) = Split(text[Scheme.Length..], '#');
        var (server, path) = Split(address, '/');
        if (server.Contains('@') || text.Contains('?'))
            throw new RejectedException(T($"Name, password and “?” do not belong in the address."));

        var host = ReadHost(server) ?? throw Invalid();
        var repository = path ?? "";
        while (repository.EndsWith('/') || repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repository = repository[..^(repository.EndsWith('/') ? 1 : 4)];
        if (repository.Length == 0)
            throw new RejectedException(T($"The repository is missing, for example https://github.com/berta/toolbox-wetter."));
        if (!IsPath(repository))
            throw Invalid();
        if (branch is not null && !IsPath(branch))
            throw new RejectedException(T($"There is no valid branch after “#”."));

        var normalized = $"{Scheme}{host}/{repository}{(branch is null ? null : $"#{branch}")}";
        // In Punycode kann der Name länger sein.
        return normalized.Length <= MaxLength
            ? new RepositoryAddress(normalized, new Uri($"{Scheme}{host}/{repository}/raw/{branch ?? "HEAD"}/{CatalogIndex.FileName}"))
            : throw TooLong();
    }

    private static string? ReadHost(string server)
    {
        try
        {
            if (server.AsSpan().ContainsAny('\\', '%')
                || !Uri.TryCreate($"{Scheme}{server}/", UriKind.Absolute, out var url) || url.PathAndQuery != "/")
                return null;
            var name = url.IdnHost.ToLowerInvariant().TrimEnd('.');
            if (url.HostNameType == UriHostNameType.IPv6)
                name = $"[{name}]";
            return name.Length == 0 || !name.All(char.IsAscii) ? null : url.IsDefaultPort ? name : $"{name}:{url.Port}";
        }
        catch (UriFormatException)
        {
            // Zeichen, die es in Namen nicht gibt.
            return null;
        }
    }

    private static (string Before, string? After) Split(string text, char separator)
        => text.IndexOf(separator) is >= 0 and var at ? (text[..at], text[(at + 1)..]) : (text, null);

    private static bool IsPath(string text) => text.Split('/').All(part => part is not ("." or "..") && ValidPart().IsMatch(part));

    private static RejectedException Invalid() => new(T($"This is not a valid address of a repository."));

    private static RejectedException TooLong() => new(T($"The address can have at most {MaxLength} characters."));

    [GeneratedRegex(@"^[A-Za-z0-9._~-]+\z")]
    private static partial Regex ValidPart();
}
