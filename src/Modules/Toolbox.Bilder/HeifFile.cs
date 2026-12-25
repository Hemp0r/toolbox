using System.Buffers.Binary;
using System.Text;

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

            var size = Size(data);
            if (size < 8 || size > (ulong)data.Length)
                return false;

            hasImage |= data.Slice(4, 4).SequenceEqual("mdat"u8);
            data = data[(int)size..];
        }
        // Kleine Bilder dürfen auch im Block "meta" stecken, das ist aber sehr selten; der Decoder prüft es selbst.
        return true;
    }

    /// <summary>Je Block die vier Buchstaben und der ganze Block, bis etwas anderes kommt.</summary>
    public static IEnumerable<(string Type, ArraySegment<byte> Box)> Boxes(ArraySegment<byte> data)
    {
        while (data.Count >= 8 && IsKnown(data.AsSpan(4, 4)))
        {
            var size = Size(data);
            if (size < 8 || size > (ulong)data.Count)
                yield break;
            yield return (Encoding.Latin1.GetString(data.AsSpan(4, 4)), data[..(int)size]);
            data = data[(int)size..];
        }
    }

    private static ulong Size(ReadOnlySpan<byte> box) => BinaryPrimitives.ReadUInt32BigEndian(box) switch
    {
        1 => box.Length < 16 ? ulong.MaxValue : BinaryPrimitives.ReadUInt64BigEndian(box[8..]),
        // Bis zum Ende der Datei; ob etwas fehlt, steht dann nirgends.
        0 => (ulong)box.Length,
        var size => size,
    };

    private static bool IsKnown(ReadOnlySpan<byte> type)
        => type.SequenceEqual("ftyp"u8) || type.SequenceEqual("meta"u8) || type.SequenceEqual("mdat"u8)
            || type.SequenceEqual("moov"u8) || type.SequenceEqual("free"u8) || type.SequenceEqual("skip"u8)
            || type.SequenceEqual("uuid"u8) || type.SequenceEqual("mpvd"u8);
}
