using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Host.Packages;

/// <summary>
/// Die Prüfsumme eines entpackten Pakets, aus Pfad und Inhalt jeder Datei. Nicht die der ZIP: In ihr stehen Zeitstempel, und
/// gebaut wird jede Woche neu.
/// </summary>
public static class PackageContent
{
    /// <returns>64 Zeichen aus 0-9 und a-f.</returns>
    public static async Task<string> HashAsync(string folder, CancellationToken ct)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => (File: file, Name: Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(file => file.Name, StringComparer.Ordinal);
        foreach (var (file, name) in files)
        {
            await using var stream = File.OpenRead(file);
            // Eindeutig: Die Prüfsumme ist immer gleich lang, und ein Zeilenende gibt es in keinem Pfad.
            all.AppendData(Encoding.UTF8.GetBytes($"{Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct))} {name}\n"));
        }
        return Convert.ToHexStringLower(all.GetHashAndReset());
    }
}
