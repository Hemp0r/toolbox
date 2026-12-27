using System.Buffers.Binary;

namespace Toolbox.Host.Packages;

/// <summary>
/// Zählt die Einträge einer ZIP. .NET liest das ganze Verzeichnis in den Speicher, bevor man danach fragen kann: Aus einem
/// Paket von 200 MB würden dabei mehrere Gigabyte. Und die Anzahl am Ende der Datei kann gelogen sein.
/// </summary>
internal static class ZipDirectory
{
    // Auch wenige Einträge füllen den Speicher, denn jeder darf 192 KB an Texten mitbringen.
    private const long MaxBytes = 16L << 20;

    private const int EndLength = 22;
    private const int HeaderLength = 46;
    private const uint EndSignature = 0x06054b50;
    private const uint HeaderSignature = 0x02014b50;

    /// <exception cref="PackageException">Zu viele Einträge, oder es ist keine gewöhnliche ZIP.</exception>
    public static void Check(Stream zip, int maxEntries)
    {
        var start = FindStart(zip);
        using var stream = new BufferedStream(zip, 81920);
        stream.Position = start;
        Span<byte> header = stackalloc byte[HeaderLength];
        long total = 0;
        for (var entries = 0; ; entries++)
        {
            if (stream.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) < HeaderLength
                || BinaryPrimitives.ReadUInt32LittleEndian(header) != HeaderSignature)
                return;
            if (entries == maxEntries)
                throw new PackageException(T($"The package has more than {maxEntries} files."));
            // Name, Zusätze und Kommentar.
            var texts = BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                + BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if ((total += HeaderLength + texts) > MaxBytes)
                throw new PackageException(T($"The directory of the package is too large."));
            stream.Seek(texts, SeekOrigin.Current);
        }
    }

    /// <returns>Wo das Verzeichnis beginnt. Gesucht wird wie in .NET der letzte Schluss, denn dahinter darf ein Kommentar stehen.</returns>
    private static long FindStart(Stream zip)
    {
        var tail = new byte[Math.Min(zip.Length, EndLength + ushort.MaxValue)];
        zip.Position = zip.Length - tail.Length;
        zip.ReadExactly(tail);
        for (var i = tail.Length - EndLength; i >= 0; i--)
        {
            var end = tail.AsSpan(i, EndLength);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != EndSignature)
                continue;
            var disk = BinaryPrimitives.ReadUInt16LittleEndian(end[4..]);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            var start = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            // Dann stünden die echten Angaben woanders. Bei 200 MB und 10.000 Dateien braucht das niemand.
            if (disk == ushort.MaxValue || count == ushort.MaxValue || start == uint.MaxValue)
                throw new PackageException(T($"The package uses the ZIP64 format, which does not work here."));
            return start;
        }
        throw new PackageException(T($"The package is not a readable ZIP file."));
    }
}
