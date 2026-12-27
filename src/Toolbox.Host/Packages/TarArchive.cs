using System.Formats.Tar;
using System.IO.Compression;

namespace Toolbox.Host.Packages;

/// <summary>Entpackt .tar.gz.</summary>
internal static class TarArchive
{
    private const int BlockLength = 512;

    // Lange Namen und Ähnliches. Mehr als ein paar KB braucht das nie.
    private const long MaxHeaderBytes = 1 << 20;

    public static async Task UnpackAsync(string file, PackageWriter writer, PackageLimits limits, CancellationToken ct)
    {
        try
        {
            await CheckAsync(file, limits, ct);
            await using var gzip = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            await using var tar = new TarReader(gzip);
            while (await tar.GetNextEntryAsync(copyData: false, ct) is { } entry)
                switch (entry.EntryType)
                {
                    case TarEntryType.GlobalExtendedAttributes:
                        break;
                    case TarEntryType.Directory:
                        if (NameOf(entry) is { Length: > 0 } folder)
                            writer.AddFolder(folder);
                        break;
                    case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                        await writer.AddFileAsync(NameOf(entry), entry.DataStream ?? Stream.Null, ct);
                        break;
                    default:
                        throw PackageWriter.NoRegularFile(entry.Name);
                }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or ArgumentException)
        {
            throw new PackageException(T($"The archive is not readable."), ex);
        }
    }

    // "tar" schreibt gern "./" davor, und Ordner enden mit "/".
    private static string NameOf(TarEntry entry)
    {
        var name = entry.Name;
        while (name.StartsWith("./", StringComparison.Ordinal))
            name = name[2..];
        return entry.EntryType == TarEntryType.Directory ? name.TrimEnd('/') is var folder && folder == "." ? "" : name.TrimEnd('/') : name;
    }

    /// <summary>
    /// Geht einmal über die Köpfe, bevor .NET sie liest: Die Angaben vor einer Datei lädt es ganz in den Speicher, egal wie
    /// groß. Und ausgepackt darf auch das, was keine Datei ist, nicht endlos sein.
    /// </summary>
    private static async Task CheckAsync(string file, PackageLimits limits, CancellationToken ct)
    {
        await using var gzip = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
        var block = new byte[BlockLength];
        var buffer = new byte[81920];
        var left = limits.UnpackedBytes + limits.Files * 4L * BlockLength;
        while (await gzip.ReadAtLeastAsync(block, BlockLength, throwOnEndOfStream: false, ct) == BlockLength && block.AsSpan().ContainsAnyExcept((byte)0))
        {
            var size = SizeOf(block);
            if ((char)block[156] is 'x' or 'g' or 'L' or 'K' && size > MaxHeaderBytes)
                throw new PackageException(T($"The archive contains entries that are too long."));
            var content = (size + BlockLength - 1) / BlockLength * BlockLength;
            if ((left -= BlockLength + content) < 0)
                throw new PackageException(T($"It is too large when unpacked."));
            while (content > 0)
            {
                var read = await gzip.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, content)), ct);
                if (read == 0)
                    throw new PackageException(T($"The archive is incomplete."));
                content -= read;
            }
        }
    }

    private static long SizeOf(byte[] header)
    {
        // Größer als 8 GB stünde sie in einer anderen Schreibweise da.
        var text = System.Text.Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' ');
        try
        {
            return text.Length == 0 ? 0 : Convert.ToInt64(text, 8);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            throw new PackageException(T($"The archive is not readable."), ex);
        }
    }
}
