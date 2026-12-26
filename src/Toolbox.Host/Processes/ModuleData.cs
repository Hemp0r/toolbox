using System.Buffers.Binary;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>
/// Liest den Stand der Daten eines Moduls direkt aus dem Kopf der SQLite-Datei. Die Datei gehört dem Modul, deshalb öffnet
/// der Kern sie dafür nicht als Datenbank und folgt keiner Verknüpfung.
/// </summary>
internal static class ModuleData
{
    // "SQLite format 3" und ein Nullbyte; bei 60 steht "PRAGMA user_version".
    private static ReadOnlySpan<byte> Magic => "SQLite format 3\0"u8;
    private const int VersionOffset = 60;

    /// <returns>
    /// null, wenn die Daten noch nicht eingerichtet sind. Das gilt auch für eine leere Datei und für Stand 0: Den richtigen
    /// trägt das Modul erst ganz zuletzt ein, davor kann es jederzeit enden.
    /// </returns>
    /// <exception cref="ModuleStartException">Es ist keine lesbare Datenbank.</exception>
    public static int? ReadVersion(InstalledModule module)
    {
        var file = new FileInfo(Path.Combine(module.DataFolder, ModuleProtocol.DatabaseFile));
        if (new DirectoryInfo(module.DataFolder).LinkTarget is not null || file.LinkTarget is not null)
            throw new ModuleStartException($"{ModuleProtocol.DatabaseFile} ist eine Verknüpfung, erwartet wird eine Datei.");
        if (!file.Exists || file.Length == 0)
            return null;

        Span<byte> header = stackalloc byte[100];
        // Die Länge vor dem Öffnen: Eine Pipe hat keine, und beim Öffnen bliebe der Kern daran hängen.
        if (file.Length < header.Length)
            throw Unreadable();
        using var stream = file.OpenRead();
        stream.ReadExactly(header);
        if (!header.StartsWith(Magic))
            throw Unreadable();
        var version = BinaryPrimitives.ReadInt32BigEndian(header[VersionOffset..]);
        return version == 0 ? null : version;
    }

    private static ModuleStartException Unreadable() => new($"{ModuleProtocol.DatabaseFile} ist keine lesbare Datenbank.");
}

/// <summary>Warum ein Modul nicht startet, als Text für den Admin.</summary>
internal sealed class ModuleStartException(string message, Exception? inner = null) : Exception(message, inner);
