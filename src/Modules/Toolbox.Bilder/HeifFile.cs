using System.Buffers.Binary;

namespace Toolbox.Bilder;

/// <summary>
/// HEIC und AVIF bestehen aus Blöcken, die ihre Länge nennen. Fehlt am Ende etwas, liefert die Bibliothek ohne
/// Fehler ein teils grünes Bild; deshalb wird das vorher geprüft.
/// </summary>
internal static class HeifFile
{
    public static bool IsComplete(ReadOnlySpan<byte> data)
    {
        var hasImage = false;
        while (data.Length > 0)
        {
            // Manche Handys hängen hinter die Bilddaten noch eigene, die keine Blöcke sind.
            if (data.Length < 8 || !IsKnown(data.Slice(4, 4)))
                return hasImage;

            ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (size == 1)
                size = data.Length < 16 ? ulong.MaxValue : BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
            else if (size == 0)
                // Bis zum Ende der Datei; ob etwas fehlt, steht dann nirgends.
                size = (ulong)data.Length;
            if (size < 8 || size > (ulong)data.Length)
                return false;

            hasImage |= data.Slice(4, 4).SequenceEqual("mdat"u8);
            data = data[(int)size..];
        }
        // Kleine Bilder dürfen auch im Block "meta" stecken, das ist aber sehr selten; der Decoder prüft es selbst.
        return true;
    }

    private static bool IsKnown(ReadOnlySpan<byte> type)
        => type.SequenceEqual("ftyp"u8) || type.SequenceEqual("meta"u8) || type.SequenceEqual("mdat"u8)
            || type.SequenceEqual("moov"u8) || type.SequenceEqual("free"u8) || type.SequenceEqual("skip"u8)
            || type.SequenceEqual("uuid"u8) || type.SequenceEqual("mpvd"u8);
}
