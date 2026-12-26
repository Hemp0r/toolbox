namespace Toolbox.Tests;

/// <summary>Ein Ordner mit kurzem Pfad: Der eines Unix-Sockets darf nur rund 100 Zeichen lang sein.</summary>
internal static class ShortTemp
{
    public static string Create()
        => OperatingSystem.IsWindows()
            ? Directory.CreateTempSubdirectory("tbx-").FullName
            : Directory.CreateDirectory($"/tmp/tbx-{Guid.NewGuid():n}"[..16]).FullName;
}
