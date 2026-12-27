using System.Globalization;

namespace Toolbox.Host.Modules;

/// <summary>Wie viel Arbeitsspeicher Kern, Module und schwere Aufgaben zusammen haben.</summary>
/// <param name="Bytes">null, wenn er sich nicht ermitteln lässt.</param>
public sealed record HostMemory(long? Bytes)
{
    // Gemessen ohne Auslagern: Das größte erlaubte Bild (50 Megapixel, durchsichtig, nach WebP) braucht mit fünf arbeitenden
    // Modulen und einem Upload bis zu 1425 MB, 1024 MiB sind also zu wenig. Mit 1536 MiB hilft das Schlafenlegen nicht mehr.
    internal const long Plenty = 1536L * 1024 * 1024;

    /// <summary>Ob er für eine schwere Aufgabe nur reicht, wenn die übrigen Module schlafen. Unbekannt gilt als knapp.</summary>
    public bool Scarce => Bytes is not { } bytes || bytes < Plenty;

    /// <summary>Die Grenze des Containers, ohne Grenze der Speicher des Hosts.</summary>
    /// <param name="root">Nur für Tests: der Ordner, unter dem /proc und /sys liegen.</param>
    public static HostMemory Read(string root = "/")
    {
        try
        {
            var limits = new List<long>();
            var known = false;
            foreach (var file in LimitFiles(root).Where(File.Exists))
            {
                known = true;
                // "max" heißt ohne Grenze.
                if (long.TryParse(File.ReadAllText(file).Trim(), CultureInfo.InvariantCulture, out var limit) && limit > 0)
                    limits.Add(limit);
            }
            // Wer die Grenze nicht sehen kann, weiß auch nicht, ob es eine gibt.
            if (!known)
                return new HostMemory((long?)null);
            // cgroup v1 schreibt ohne Grenze eine riesige Zahl, deshalb zählt immer das Kleinere.
            var total = File.ReadLines(Path.Combine(root, "proc/meminfo")).First(line => line.StartsWith("MemTotal:", StringComparison.Ordinal));
            limits.Add(long.Parse(total.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024);
            return new HostMemory(limits.Min());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or FormatException or OverflowException or IndexOutOfRangeException)
        {
            return new HostMemory((long?)null);
        }
    }

    /// <summary>Die eigene Gruppe und alle darüber, denn jede kann eine Grenze haben.</summary>
    private static IEnumerable<string> LimitFiles(string root)
    {
        yield return Path.Combine(root, "sys/fs/cgroup/memory/memory.limit_in_bytes");
        var own = File.ReadLines(Path.Combine(root, "proc/self/cgroup")).FirstOrDefault(line => line.StartsWith("0::/", StringComparison.Ordinal));
        for (var group = own?[4..]; group is not null; group = Path.GetDirectoryName(group))
            // Im Container steht hier manchmal ein Weg, den es nur auf dem Host gibt. Dann bleibt die oberste Gruppe, seine eigene.
            yield return Path.Combine(root, "sys/fs/cgroup", group, "memory.max");
    }
}
