using System.Buffers.Binary;
using System.Text;

namespace Toolbox.Bilder;

/// <summary>
/// HEIC und AVIF bestehen aus Blöcken, die ihre Länge nennen. Fehlt am Ende etwas, liefert die Bibliothek ohne
/// Fehler ein teils grünes Bild; deshalb wird das vorher geprüft.
/// </summary>
internal static class HeifFile
{
    private const int MaxItems = 100_000;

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
        => Split(data, onlyKnown: true);

    private static IEnumerable<(string Type, ArraySegment<byte> Box)> Children(ArraySegment<byte> data)
        => Split(data, onlyKnown: false);

    private static IEnumerable<(string Type, ArraySegment<byte> Box)> Split(ArraySegment<byte> data, bool onlyKnown)
    {
        while (data.Count >= 8 && (!onlyKnown || IsKnown(data.AsSpan(4, 4))))
        {
            var size = Size(data);
            if (size < 8 || size > (ulong)data.Count)
                yield break;
            yield return (Encoding.Latin1.GetString(data.AsSpan(4, 4)), data[..(int)size]);
            data = data[(int)size..];
        }
    }

    /// <summary>
    /// Was außer dem Hauptbild im Verzeichnis steht: Vorschaubilder ("thmb"), Zusatzkanäle ("auxl", etwa Tiefe, HDR oder
    /// Durchsicht), HDR in neuer Schreibweise ("tmap") und unbekannte Angaben ("mime", "uri"). Kacheln zählen nicht.
    /// </summary>
    /// <param name="Pictures">Eigenständige Bilder, das Hauptbild mitgezählt.</param>
    public sealed record Directory(int Pictures, IReadOnlyDictionary<string, int> Extras);

    public static Directory ReadDirectory(ArraySegment<byte> data)
    {
        var meta = Boxes(data).FirstOrDefault(box => box.Type == "meta").Box;
        // Nach Länge und Name stehen in "meta" und seinen Listen noch vier Byte Fassung und Schalter.
        var parts = meta.Count < 12 ? [] : Children(meta[12..]).ToList();
        var extras = new Dictionary<string, int>();
        void Count(string name) => extras[name] = extras.GetValueOrDefault(name) + 1;

        var belongs = new HashSet<uint>();
        foreach (var (_, list) in parts.Where(part => part.Type == "iref" && part.Box.Count >= 12))
        {
            var wide = list[8] != 0;
            foreach (var (type, box) in Children(list[12..]))
            {
                var at = 8;
                if (Id(box, ref at, wide) is not { } from || type is not ("thmb" or "auxl" or "dimg"))
                    continue;
                if (type != "dimg")
                {
                    if (belongs.Add(from))
                        Count(type);
                    continue;
                }
                // Die Teile, aus denen ein Bild entsteht
                at += 2;
                while (belongs.Count < MaxItems && Id(box, ref at, wide) is { } part)
                    belongs.Add(part);
            }
        }

        var pictures = 0;
        foreach (var (_, list) in parts.Where(part => part.Type == "iinf" && part.Box.Count >= 14))
            foreach (var (type, box) in Children(list[(list[8] == 0 ? 14 : Math.Min(16, list.Count))..]))
            {
                // Ältere Fassungen nennen keine Art.
                if (type != "infe" || box.Count < 12 || box[8] is not (2 or 3))
                    continue;
                var at = 12;
                if (Id(box, ref at, box[8] == 3) is not { } id || at + 6 > box.Count)
                    continue;
                switch (Encoding.Latin1.GetString(box.AsSpan(at + 2, 4)))
                {
                    // Beides liest ImageMagick.
                    case "Exif":
                    case "mime" when box.AsSpan().IndexOf("application/rdf+xml"u8) >= 0:
                        break;
                    case ("mime" or "uri " or "tmap") and var kind:
                        Count(kind.Trim());
                        break;
                    default:
                        // Der letzte Schalter heißt "nicht anzeigen".
                        if ((box[11] & 1) == 0 && !belongs.Contains(id))
                            pictures++;
                        break;
                }
            }
        return new Directory(pictures, extras);
    }

    private static uint? Id(ArraySegment<byte> box, ref int at, bool wide)
    {
        var length = wide ? 4 : 2;
        if (at + length > box.Count)
            return null;
        var id = wide ? BinaryPrimitives.ReadUInt32BigEndian(box.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(box.AsSpan(at));
        at += length;
        return id;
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
