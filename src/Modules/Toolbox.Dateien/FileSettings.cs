using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Toolbox.Dateien;

/// <summary>Die Einstellungen unter "Dateien".</summary>
internal sealed record FileSettings(string Directory, long MaxFileBytes, long MaxUserBytes, int Days)
{
    private const long Megabyte = 1024 * 1024;

    public static FileSettings Read(IConfiguration config)
    {
        var directory = config["Dateien:Directory"];
        return new FileSettings(
            Path.GetFullPath(string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(config["Data:Directory"] ?? "/data", "dateien")
                : directory),
            Number(config, "MaxFileMegabytes", 1024, 1024 * 1024) * Megabyte,
            Number(config, "MaxUserMegabytes", 10 * 1024, 1024 * 1024 * 1024) * Megabyte,
            Number(config, "Days", 7, 3650));
    }

    private static int Number(IConfiguration config, string name, int standard, int max)
    {
        var text = config[$"Dateien:{name}"];
        if (string.IsNullOrWhiteSpace(text))
            return standard;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value >= 1 && value <= max
                ? value
                : throw new InvalidOperationException(
                    $"Dateien:{name} muss eine ganze Zahl von 1 bis {max} sein, nicht \"{text}\".");
    }
}
