using Microsoft.Extensions.Configuration;

namespace Toolbox.Dateien;

/// <summary>Was unter "settings" in module.json steht. Geprüft und mit den Vorgaben gefüllt hat es der Kern.</summary>
internal sealed record FileSettings(long MaxFileBytes, long MaxUserBytes, int Days)
{
    private const long Megabyte = 1024 * 1024;

    public static FileSettings Read(IConfiguration config) => new(
        config.GetValue<long>("maxFileMegabytes") * Megabyte,
        config.GetValue<long>("maxUserMegabytes") * Megabyte,
        config.GetValue<int>("days"));
}
