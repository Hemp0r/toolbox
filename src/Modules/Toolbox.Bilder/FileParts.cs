using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Unicode;

namespace Toolbox.Bilder;

/// <summary>
/// Geht PNG und GIF Abschnitt für Abschnitt durch. ImageMagick mischt eigene Angaben unter den Text aus PNG und hört bei
/// GIF nach dem ersten Bild auf; "keine Metadaten" stimmte dann nicht.
/// </summary>
internal static class FileParts
{
    // Mehr zeigt die Seite ohnehin nicht, und ein kleiner Abschnitt kann sich zu Gigabyte entpacken.
    private const int MaxText = 4_000;

    /// <summary>So heißt in <see cref="Gif"/> ein Bild.</summary>
    public const string GifPicture = "picture";

    /// <returns>Je Abschnitt die vier Buchstaben und der Inhalt, bis zum Ende des Bildes.</returns>
    public static IEnumerable<(string Type, ArraySegment<byte> Content)> Png(ArraySegment<byte> data)
    {
        for (var at = 8; at + 12 <= data.Count;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            if (length > data.Count - at - 12)
                yield break;
            var type = Encoding.Latin1.GetString(data.AsSpan(at + 4, 4));
            yield return (type, data.Slice(at + 8, (int)length));
            if (type == "IEND")
                yield break;
            at += (int)length + 12;
        }
    }

    /// <summary>Name und Text aus "tEXt", "zTXt" oder "iTXt"; null, wenn sie sich nicht lesen lassen.</summary>
    public static (string Name, string Text)? PngText(string type, ArraySegment<byte> content)
    {
        var name = content.AsSpan().IndexOf((byte)0);
        if (name < 0)
            return null;
        var text = content[(name + 1)..];
        var packed = type == "zTXt";
        if (type == "zTXt")
            text = text[Math.Min(1, text.Count)..];
        else if (type == "iTXt")
        {
            if (text.Count < 2)
                return null;
            packed = text[0] == 1;
            text = text[2..];
            // Sprache und übersetzter Name
            for (var skip = 0; skip < 2; skip++)
            {
                var end = text.AsSpan().IndexOf((byte)0);
                if (end < 0)
                    return null;
                text = text[(end + 1)..];
            }
        }
        if (packed)
        {
            if (Unpack(text) is not { } unpacked)
                return null;
            text = unpacked;
        }
        return (Text(content[..name]), Text(text));
    }

    /// <summary>
    /// Je Block sein Name, "comment" für Kommentare, leer für die Steuerung, und der Inhalt samt den Längen zwischen seinen
    /// Teilen.
    /// </summary>
    public static IEnumerable<(string Name, ArraySegment<byte> Content)> Gif(ArraySegment<byte> data)
    {
        if (data.Count < 13)
            yield break;
        var at = 13 + ColorTable(data[10]);
        while (at + 2 < data.Count)
        {
            var name = "";
            if (data[at] == 0x2C && at + 10 < data.Count)
            {
                name = GifPicture;
                at += 11 + ColorTable(data[at + 9]);
            }
            else if (data[at] == 0x21)
            {
                name = data[at + 1] switch { 0xFE => "comment", 0x01 => "text", _ => "" };
                if (data[at + 1] == 0xFF && at + 14 <= data.Count && data[at + 2] == 11)
                {
                    name = Encoding.Latin1.GetString(data.AsSpan(at + 3, 11));
                    at += 12;
                }
                at += 2;
            }
            else
                yield break;
            var start = at;
            while (at < data.Count && data[at] != 0)
                at += data[at] + 1;
            if (start < data.Count)
                yield return (name, data[start..Math.Min(at, data.Count)]);
            at++;
        }
    }

    /// <summary>Der Inhalt eines Blocks ohne die Längen.</summary>
    public static byte[] Join(ArraySegment<byte> content)
    {
        var joined = new List<byte>(content.Count);
        for (var at = 0; at < content.Count; at += content[at] + 1)
            joined.AddRange(content.AsSpan(at + 1, Math.Min(content[at], content.Count - at - 1)));
        return [.. joined];
    }

    /// <summary>Die Norm sagt oft Latin-1, viele Programme schreiben trotzdem UTF-8.</summary>
    public static string Text(ReadOnlySpan<byte> bytes)
        => (Utf8.IsValid(bytes) ? Encoding.UTF8 : Encoding.Latin1).GetString(bytes);

    private static byte[]? Unpack(ArraySegment<byte> packed)
    {
        try
        {
            using var zip = new ZLibStream(new MemoryStream(packed.Array!, packed.Offset, packed.Count), CompressionMode.Decompress);
            var text = new byte[MaxText];
            var length = zip.ReadAtLeast(text, MaxText, throwOnEndOfStream: false);
            // Nicht mitten in einem Zeichen aufhören, sonst wäre es kein UTF-8 mehr.
            while (length == MaxText && length > 0 && (text[length - 1] & 0x80) != 0)
                length--;
            return text[..length];
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static int ColorTable(byte flags) => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 7) + 1);
}
