using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;

namespace Toolbox.Bilder;

/// <param name="Width">Wie man das Bild sieht, also schon gedreht.</param>
/// <param name="Taken">Etwa "2026-08-14T18:42:00", mit Zeitzone nur, wenn sie im Bild steht.</param>
/// <param name="Other">Alles, was nicht schon in den Feldern davor steht, mit technischem Namen.</param>
/// <param name="OnlyFirstStays">Ob die Datei weitere Bilder enthält. Beim Umwandeln zählt nur das erste.</param>
internal sealed record ImageMetadata(
    string Format, int Width, int Height, string? Taken, string? Camera, string? Lens, string? Exposure,
    double? Latitude, double? Longitude, string? Software, string? Artist, string? Description,
    IReadOnlyList<MetadataValue> Other, bool OnlyFirstStays);

internal sealed record MetadataValue(string Name, string Value);

/// <summary>
/// Liest, was außer dem Bild selbst in einer Datei steht: EXIF, XMP, IPTC, Kommentar und Text. Läuft im eigenen Prozess
/// (<see cref="Worker"/>).
/// </summary>
internal sealed partial class MetadataReader
{
    private const int MaxLength = 500;
    private const int MaxValues = 300;
    private const int MaxDepth = 16;
    private const int IptcInPhotoshop = 1028;

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    // Dateien dürfen eigene Kürzel benutzen, die Felder werden aber unter den üblichen gesucht.
    private static readonly Dictionary<string, string> Prefixes = new()
    {
        ["http://ns.adobe.com/exif/1.0/"] = "exif",
        ["http://ns.adobe.com/exif/1.0/aux/"] = "aux",
        ["http://cipa.jp/exif/1.0/"] = "exifEX",
        ["http://ns.adobe.com/tiff/1.0/"] = "tiff",
        ["http://ns.adobe.com/xap/1.0/"] = "xmp",
        ["http://purl.org/dc/elements/1.1/"] = "dc",
        ["http://ns.adobe.com/photoshop/1.0/"] = "photoshop",
    };

    // Beschreibt nur, wie die Datei aufgebaut ist und wie herum man das Bild hält. Über die Aufnahme sagt es nichts.
    private static readonly HashSet<string> Structure =
    [
        "ImageWidth", "ImageLength", "PixelXDimension", "PixelYDimension", "Orientation", "BitsPerSample", "Compression",
        "PhotometricInterpretation", "FillOrder", "SamplesPerPixel", "RowsPerStrip", "StripOffsets", "StripByteCounts",
        "MinSampleValue", "MaxSampleValue", "PlanarConfiguration", "XResolution", "YResolution", "ResolutionUnit",
        "SampleFormat", "ExtraSamples", "Predictor", "ColorMap", "TransferFunction", "WhitePoint", "PrimaryChromaticities",
        "TileWidth", "TileLength", "TileOffsets", "TileByteCounts", "SubfileType", "OldSubfileType",
        "SubIFDOffset", "GPSIFDOffset", "PageNumber", "JPEGTables", "JPEGInterchangeFormat", "JPEGInterchangeFormatLength",
        "YCbCrCoefficients", "YCbCrSubsampling", "YCbCrPositioning", "ReferenceBlackWhite", "ComponentsConfiguration",
        "CompressedBitsPerPixel", "ExifVersion", "FlashpixVersion", "ColorSpace", "GPSVersionID", "NativeDigest",
        "photoshop:ColorMode", "photoshop:ICCProfile", "IPTC:RecordVersion",
        // In TIFF: weitere Bilder, und als Ganzes noch einmal XMP, IPTC, Photoshop und Farbprofil.
        "330", "XMP", "33723", "34377", "34675", "37724",
    ];

    /// <summary>Die Abschnitte eines PNG, die das Bild selbst beschreiben. "iDOT", "orNT", "caNv" und "vpAg" auch.</summary>
    private static readonly HashSet<string> PngPicture =
    [
        "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "cHRM", "gAMA", "iCCP", "sBIT", "sRGB", "cICP", "mDCV", "cLLI", "bKGD",
        "hIST", "pHYs", "sPLT", "acTL", "fcTL", "fdAT", "iDOT", "CgBI", "orNT", "caNv", "vpAg",
        // Liest ImageMagick.
        "eXIf",
    ];

    /// <summary>Bild, Steuerung, Wiederholung, Farbprofil, und was ImageMagick liest oder unten eigens drankommt.</summary>
    private static readonly HashSet<string> GifPicture =
        ["", FileParts.GifPicture, "NETSCAPE2.0", "ANIMEXTS1.0", "ICCRGBG1012", "MGKIPTC0000", "XMP DataXMP"];

    private static readonly NumberFormatInfo German = new()
    {
        NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NumberGroupSizes = [3],
    };

    private static NumberFormatInfo Numbers => CultureInfo.CurrentUICulture.Code() == "de" ? German : NumberFormatInfo.InvariantInfo;

    /// <summary>Alles Gefundene in der Reihenfolge der Datei. Was in ein Feld kommt, fällt heraus.</summary>
    private readonly OrderedDictionary<string, string> _values = [];
    private readonly HashSet<string> _used = [];
    private readonly IExifProfile? _exif;
    private readonly bool _onlyFirstStays;

    private MetadataReader(MagickImage image, MagickFormat format, ArraySegment<byte> data)
    {
        var morePictures = HiddenParts.CountMorePictures(format, data);
        _onlyFirstStays = morePictures > 0 || HiddenParts.HasFilm(format, data);
        // Bei TIFF stehen die Angaben in der Datei selbst, und ImageMagick gibt sie nicht als EXIF heraus.
        _exif = format == MagickFormat.Tiff ? new ExifProfile([.. "Exif\0\0"u8, .. data]) : image.GetExifProfile();
        ReadExif(format, image.GetProfile("exif")?.ToByteArray()?.Length ?? 0);
        ReadXmp(format == MagickFormat.Gif ? FindXmpInGif(data) : image.GetXmpProfile()?.ToByteArray());
        foreach (var value in image.GetIptcProfile()?.Values ?? [])
            Add($"IPTC:{value.Tag}", value.Value);
        // IPTC steckt selbst darin und steht schon da, alles andere aber nicht, etwa eine alte Vorschau.
        if (image.Get8BimProfile() is { } photoshop && photoshop.Values.Any(value => value.Id != IptcInPhotoshop))
            Add("8BIM", Bytes(photoshop.ToByteArray()?.Length ?? 0));
        foreach (var name in image.ProfileNames)
            if (name is not ("exif" or "xmp" or "iptc" or "icc" or "icm" or "8bim")
                && !name.StartsWith("gif:", StringComparison.Ordinal))
                Add(name.ToUpperInvariant(), Bytes(image.GetProfile(name)?.ToByteArray()?.Length ?? 0));
        if (format == MagickFormat.Png)
            ReadPng(data);
        else if (format == MagickFormat.Gif)
            ReadGif(data);
        // In TIFF ist der Kommentar nur noch einmal die Beschreibung.
        else if (format != MagickFormat.Tiff)
            Add("comment", image.GetAttribute("comment"));
        foreach (var (name, length) in HiddenParts.Find(format, data))
            Add(name, Bytes(length));
        // Eine Animation sieht man. Weitere Seiten zeigt dagegen kaum ein Programm.
        if (format is MagickFormat.Tiff or MagickFormat.Heic or MagickFormat.Avif && morePictures > 0)
            Add(T($"More pictures").ToString(), morePictures.ToString("#,##0", Numbers));
        if (format is MagickFormat.Heic or MagickFormat.Avif)
            foreach (var (name, count) in HeifFile.ReadDirectory(data).Extras)
                // Durchsicht ist auch ein Zusatzkanal, gehört aber zum Bild.
                if (count - (name == "auxl" && image.HasAlpha ? 1 : 0) is > 0 and var extra)
                    Add($"{format.ToString().ToUpperInvariant()}:{name}", extra.ToString("#,##0", Numbers));
    }

    /// <summary>
    /// Beim Überfliegen liefert ImageMagick EXIF, XMP und IPTC nicht: bei WebP und GIF gar nicht, bei PNG nur, was vor
    /// den Bilddaten steht.
    /// </summary>
    public static bool NeedsPixels(MagickFormat format)
        => format is MagickFormat.Png or MagickFormat.WebP or MagickFormat.Gif;

    public static ImageMetadata Read(MagickImage image, MagickFormat format, ArraySegment<byte> data)
        => new MetadataReader(image, format, data).Collect(image, format);

    private ImageMetadata Collect(MagickImage image, MagickFormat format)
    {
        var (width, height) = ((int)image.Width, (int)image.Height);
        if (image.Orientation >= Orientation.LeftTop)
            (width, height) = (height, width);
        var location = PickLocation();
        var result = new ImageMetadata(
            format == MagickFormat.WebP ? "WebP" : format.ToString().ToUpperInvariant(),
            width,
            height,
            Pick(
                (ExifDate(ExifTag.DateTimeOriginal, ExifTag.OffsetTimeOriginal), ["DateTimeOriginal", "OffsetTimeOriginal"]),
                (XmpDate("exif:DateTimeOriginal"), ["exif:DateTimeOriginal"]),
                (XmpDate("photoshop:DateCreated"), ["photoshop:DateCreated"]),
                // Bei Scans nur der Tag, an dem der Scanner lief.
                (ExifDate(ExifTag.DateTimeDigitized, ExifTag.OffsetTimeDigitized), ["DateTimeDigitized", "OffsetTimeDigitized"]),
                (XmpDate("xmp:CreateDate"), ["xmp:CreateDate"])),
            Pick(
                (Camera("Make", "Model"), ["Make", "Model"]),
                (Camera("tiff:Make", "tiff:Model"), ["tiff:Make", "tiff:Model"])),
            PickText("LensModel", "exifEX:LensModel", "aux:Lens"),
            PickExposure(),
            location?.Latitude,
            location?.Longitude,
            PickText("Software", "xmp:CreatorTool", "tiff:Software"),
            PickText("Artist", "dc:creator", "tiff:Artist"),
            PickText("ImageDescription", "dc:description", "tiff:ImageDescription"),
            [],
            _onlyFirstStays);
        return result with
        {
            Other =
            [
                .. _values.Where(value => !_used.Contains(value.Key)).Take(MaxValues)
                    .Select(value => new MetadataValue(value.Key, value.Value)),
            ],
        };
    }

    /// <summary>
    /// Nimmt den ersten Wert, den es gibt. Steht derselbe noch an anderer Stelle, gilt er auch dort als gezeigt; steht
    /// dort etwas anderes, bleibt es unter dem Übrigen sichtbar.
    /// </summary>
    private string? Pick(params ReadOnlySpan<(string? Value, string[] Names)> sources)
    {
        string? found = null;
        foreach (var (value, names) in sources)
        {
            if (value is null)
                continue;
            found ??= value;
            if (value == found)
                _used.UnionWith(names);
        }
        return found;
    }

    private string? PickText(params string[] names)
        => Pick([.. names.Select(name => (_values.GetValueOrDefault(name), new[] { name }))]);

    private string? PickExposure()
    {
        string?[] parts =
        [
            Pick(
                (Time(ExifNumber(ExifTag.ExposureTime)), ["ExposureTime"]),
                (Time(XmpNumber("exif:ExposureTime")), ["exif:ExposureTime"])),
            Pick(
                (Aperture(ExifNumber(ExifTag.FNumber)), ["FNumber"]),
                (Aperture(XmpNumber("exif:FNumber")), ["exif:FNumber"])),
            Pick(
                (Iso(ExifIso()), ["ISOSpeedRatings", "RecommendedExposureIndex"]),
                (Iso(XmpNumber("exif:ISOSpeedRatings")), ["exif:ISOSpeedRatings"]),
                (Iso(XmpNumber("exifEX:PhotographicSensitivity")), ["exifEX:PhotographicSensitivity"])),
            Pick(
                (Focal(ExifNumber(ExifTag.FocalLength)), ["FocalLength"]),
                (Focal(XmpNumber("exif:FocalLength")), ["exif:FocalLength"])),
        ];
        var known = string.Join(", ", parts.Where(part => part is not null));
        return known.Length == 0 ? null : known;

        static string? Time(double? seconds) => seconds switch
        {
            null => null,
            < 0.3 => $"1/{Math.Round(1 / seconds.Value).ToString("0", Numbers)} s",
            _ => $"{seconds.Value.ToString("0.#", Numbers)} s",
        };
        static string? Aperture(double? number) => number is null
            ? null
            : $"f/{number.Value.ToString(number < 1 ? "0.##" : "0.#", Numbers)}";
        static string? Iso(double? speed) => speed > 0 ? $"ISO {speed.Value.ToString("0", Numbers)}" : null;
        static string? Focal(double? length) => length is null ? null : $"{length.Value.ToString("0.#", Numbers)} mm";
    }

    private (double Latitude, double Longitude)? PickLocation()
    {
        var exif = Location(
            ExifDegrees(ExifTag.GPSLatitude, ExifTag.GPSLatitudeRef), ExifDegrees(ExifTag.GPSLongitude, ExifTag.GPSLongitudeRef));
        var xmp = Location(XmpDegrees("exif:GPSLatitude"), XmpDegrees("exif:GPSLongitude"));
        if (exif is not null)
            _used.UnionWith(["GPSLatitude", "GPSLatitudeRef", "GPSLongitude", "GPSLongitudeRef"]);
        // Beide sind verschieden gerundet. Meinen sie wirklich zwei Orte, muss der zweite sichtbar bleiben.
        if (xmp is not null && (exif is null || Near(exif.Value.Latitude, xmp.Value.Latitude)
            && Near(exif.Value.Longitude, xmp.Value.Longitude)))
            _used.UnionWith(
                ["exif:GPSLatitude", "exif:GPSLatitudeRef", "exif:GPSLongitude", "exif:GPSLongitudeRef"]);
        return exif ?? xmp;

        static bool Near(double a, double b) => Math.Abs(a - b) < 0.0001;
        static (double Latitude, double Longitude)? Location(double? latitude, double? longitude)
            => latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
                ? (Math.Round(latitude.Value, 5), Math.Round(longitude.Value, 5))
                : null;
    }

    private void ReadExif(MagickFormat format, int length)
    {
        if (_exif is null)
            return;
        var values = _exif.Values.ToList();
        var unreadable = _exif.InvalidTags.ToList();
        foreach (var value in values)
            Add(value.Tag.ToString()!, ExifText(value));
        foreach (var tag in unreadable)
            Add(tag.ToString()!, T($"not readable").ToString());
        // Zeigt oft noch das Bild vor dem Bearbeiten.
        if (_exif.ThumbnailLength > 0)
            Add("Thumbnail", Bytes(_exif.ThumbnailLength));
        if (values.Count == 0 && unreadable.Count == 0 && format != MagickFormat.Tiff)
            Add("EXIF", Bytes(length));
    }

    private static string ExifText(IExifValue value)
    {
        var name = value.Tag.ToString()!;
        return value.GetValue() switch
        {
            null => "",
            byte[] bytes when name.StartsWith("XP", StringComparison.Ordinal) => Encoding.Unicode.GetString(bytes),
            byte[] bytes when name is "UserComment" or "GPSProcessingMethod" or "GPSAreaInformation" => EncodedText(bytes),
            byte[] bytes => Bytes(bytes.Length),
            // Mehr passt ohnehin nicht hin.
            Array items => string.Join("; ", items.Cast<object>().Take(MaxLength).Select(ItemText)),
            var item => ItemText(item),
        };
    }

    private static string ItemText(object item) => item switch
    {
        Rational number => Fraction(number.Numerator, number.Denominator),
        SignedRational number => Fraction(number.Numerator, number.Denominator),
        double number => number.ToString("0.####", Numbers),
        float number => number.ToString("0.####", Numbers),
        _ => Convert.ToString(item, CultureInfo.InvariantCulture) ?? "",
    };

    private static string Fraction(double numerator, double denominator) => denominator == 0
        ? string.Create(CultureInfo.InvariantCulture, $"{numerator}/{denominator}")
        : (numerator / denominator).ToString("0.######", Numbers);

    /// <summary>Die ersten acht Byte nennen die Zeichen, in denen der Text dahinter steht.</summary>
    private static string EncodedText(byte[] bytes)
    {
        if (bytes.Length < 8)
            return Bytes(bytes.Length);
        if (bytes.AsSpan().StartsWith("ASCII"u8))
            return Encoding.UTF8.GetString(bytes.AsSpan(8));
        if (bytes.AsSpan().StartsWith("UNICODE"u8))
            return Utf16(bytes.AsSpan(8));
        // Viele Kameras füllen das Feld nur mit Nullen oder Leerzeichen auf.
        return bytes.AsSpan().ContainsAnyExcept((byte)0, (byte)' ') ? Bytes(bytes.Length) : "";
    }

    /// <summary>Welches Byte zuerst kommt, sagt EXIF nicht verlässlich, die Nullen in lateinischem Text aber schon.</summary>
    private static string Utf16(ReadOnlySpan<byte> text)
    {
        if (text is [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..])
            return (text[0] == 0xFE ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(text[2..]);
        var balance = 0;
        for (var at = 0; at + 1 < text.Length; at += 2)
            balance += (text[at] == 0 ? 1 : 0) - (text[at + 1] == 0 ? 1 : 0);
        return (balance > 0 ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(text);
    }

    private void ReadXmp(byte[]? xmp)
    {
        if (xmp is null)
            return;
        var used = xmp.AsMemory().TrimEnd((byte)0);
        try
        {
            using var stream = new MemoryStream(used.ToArray());
            // Ohne DTD und ohne Verweise nach außen: Sonst läse das Bild Dateien des Servers oder bliese sich auf.
            using var reader = XmlReader.Create(
                stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var rdf = XDocument.Load(reader).Descendants(Rdf + "RDF").ToList();
            // Meist "rdf:Description", erlaubt ist aber jeder Name.
            foreach (var description in rdf.Elements())
                ReadXmp(description, "", 0);
            if (rdf.Count == 0)
                Add("XMP", Bytes(xmp.Length), always: true);
        }
        catch (XmlException)
        {
            // Lesen lässt es sich nicht, da ist aber etwas.
            Add("XMP", Bytes(xmp.Length), always: true);
        }
    }

    /// <summary>In GIF steht XMP am Stück. Dahinter folgen eine Eins und alle Byte von 255 abwärts.</summary>
    private static byte[]? FindXmpInGif(ArraySegment<byte> data)
    {
        foreach (var (name, content) in FileParts.Gif(data))
        {
            if (name != "XMP DataXMP")
                continue;
            var end = content.AsSpan().IndexOf((ReadOnlySpan<byte>)[1, 0xFF, 0xFE, 0xFD]);
            return [.. end < 0 ? content : content[..end]];
        }
        return null;
    }

    private void ReadGif(ArraySegment<byte> data)
    {
        foreach (var (name, content) in FileParts.Gif(data))
            if (name is "comment" or "text")
                Add(name, FileParts.Text(FileParts.Join(content)));
            else if (!GifPicture.Contains(name))
                Add($"GIF:{name}", Bytes(FileParts.Join(content).Length));
    }

    private void ReadPng(ArraySegment<byte> data)
    {
        // Was unter demselben Namen etwas anderes sagt, darf nicht verschwinden.
        var before = new Dictionary<string, string>(_values);
        foreach (var (type, content) in FileParts.Png(data))
            if (type == "tIME" && content.Count == 7)
                Add(type, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{content[0] << 8 | content[1]:0000}-{content[2]:00}-{content[3]:00} {content[4]:00}:{content[5]:00}:{content[6]:00}"));
            else if (type is "tEXt" or "zTXt" or "iTXt" && FileParts.PngText(type, content) is var (name, text))
            {
                // Beides liest ImageMagick, es steht schon da.
                if (name == "XML:com.adobe.xmp" || name.StartsWith("Raw profile type ", StringComparison.Ordinal))
                    continue;
                if (!before.TryGetValue(name, out var known))
                    Add(name, text, always: true);
                else if (known != Shorten(text))
                    Add($"PNG:{name}", text);
            }
            else if (!PngPicture.Contains(type))
                Add($"PNG:{type}", Bytes(content.Count));
    }

    private void ReadXmp(XElement element, string path, int depth)
    {
        foreach (var attribute in element.Attributes())
            if (attribute.Name == Rdf + "resource")
                Add(path, attribute.Value);
            else if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != Rdf
                && attribute.Name.Namespace != XNamespace.Xml)
                Add(Below(path, attribute.Name, element), attribute.Value);
        if (!element.HasElements)
        {
            if (path.Length > 0)
                Add(path, element.Value);
            return;
        }
        // Tiefer geschachtelt ist nur, was den Prozess zum Absturz bringen soll.
        if (depth == MaxDepth)
        {
            Add(path, "…");
            return;
        }
        foreach (var child in element.Elements())
            // Listen und ihre Einträge haben keinen eigenen Namen.
            ReadXmp(child, child.Name.Namespace == Rdf ? path : Below(path, child.Name, child), depth + 1);
    }

    private static string Below(string path, XName name, XElement scope)
    {
        var prefix = Prefixes.GetValueOrDefault(name.NamespaceName) ?? scope.GetPrefixOfNamespace(name.Namespace);
        var own = prefix is null ? name.LocalName : $"{prefix}:{name.LocalName}";
        return path.Length == 0 ? own : $"{path}/{own}";
    }

    /// <param name="always">Auch, wenn der Name sonst nur den Aufbau der Datei beschreibt.</param>
    private void Add(string name, string? value, bool always = false)
    {
        var text = value?.Trim('\0', ' ', '\r', '\n', '\t');
        var plain = name.StartsWith("tiff:", StringComparison.Ordinal) || name.StartsWith("exif:", StringComparison.Ordinal)
            ? name[5..]
            : name;
        if (string.IsNullOrEmpty(text) || !always && Structure.Contains(plain))
            return;
        name = Shorten(name);
        if (!_values.TryGetValue(name, out var before))
            _values[name] = Shorten(text);
        // Was schon gekürzt ist, wächst nicht weiter: Manche Bilder nennen Zehntausende Vorgänger.
        else if (before.Length <= MaxLength)
            _values[name] = Shorten($"{before}, {text}");
    }

    private static string Shorten(string text)
    {
        if (text.Length <= MaxLength)
            return text;
        // Ein Emoji besteht aus zwei Zeichen, ein halbes ist keines.
        var end = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return text[..end] + "…";
    }

    private static string Bytes(long count)
        => (count == 1 ? T($"1 byte") : T($"{count.ToString("#,##0", Numbers)} bytes")).ToString();

    private string? Camera(string makeName, string modelName)
    {
        var (make, model) = (_values.GetValueOrDefault(makeName), _values.GetValueOrDefault(modelName));
        // "Canon" und "Canon EOS R5", "NIKON CORPORATION" und "NIKON D750"
        return make is null || model?.StartsWith(make.Split(' ')[0], StringComparison.OrdinalIgnoreCase) == true
            ? model
            : model is null ? make : $"{make} {model}";
    }

    private string? ExifDate(ExifTag<string> date, ExifTag<string> zone)
    {
        if (!DateTime.TryParseExact(
            _exif?.GetValue(date)?.Value?.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var taken))
            return null;
        var offset = _exif!.GetValue(zone)?.Value?.Trim('\0', ' ');
        return taken.ToString("s", CultureInfo.InvariantCulture) + (offset is not null && Zone().IsMatch(offset) ? offset : "");
    }

    private string? XmpDate(string name)
        => XmpDateTime().Match(_values.GetValueOrDefault(name, "")) is { Success: true } match
            && DateTime.TryParseExact(
                $"{match.Groups["day"].Value}T{match.Groups["time"].Value}{(match.Groups["seconds"] is { Success: true } s ? s.Value : ":00")}",
                "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken)
            ? taken.ToString("s", CultureInfo.InvariantCulture) + match.Groups["zone"].Value
            : null;

    private double? ExifNumber(ExifTag<Rational> tag)
        => _exif?.GetValue(tag)?.Value is { Numerator: > 0, Denominator: > 0 } number ? number.ToDouble() : null;

    private double? XmpNumber(string name)
    {
        var parts = _values.GetValueOrDefault(name, "").Split('/');
        if (parts.Length > 2 || !Parse(parts[0], out var number))
            return null;
        if (parts.Length == 2)
            number = Parse(parts[1], out var divisor) && divisor > 0 ? number / divisor : 0;
        return number > 0 ? number : null;
    }

    private double? ExifIso()
    {
        double? iso = _exif?.GetValue(ExifTag.ISOSpeedRatings)?.Value is [var first, ..] ? first : null;
        // Mehr passt in das Feld nicht hinein, der richtige Wert steht dann daneben.
        return iso == ushort.MaxValue ? _exif!.GetValue(ExifTag.RecommendedExposureIndex)?.Value ?? iso : iso;
    }

    private double? ExifDegrees(ExifTag<Rational[]> tag, ExifTag<string> direction)
    {
        if (_exif?.GetValue(tag)?.Value is not { Length: 3 } parts || parts.Any(part => part.Denominator == 0))
            return null;
        var degrees = parts[0].ToDouble() + parts[1].ToDouble() / 60 + parts[2].ToDouble() / 3600;
        return Signed(degrees, _exif.GetValue(direction)?.Value?.Trim('\0', ' '));
    }

    private double? XmpDegrees(string name)
    {
        var text = _values.GetValueOrDefault(name, "");
        if (XmpAngle().Match(text) is not { Success: true } match)
            // Manche Programme schreiben gleich eine Zahl, mit Vorzeichen oder der Richtung daneben.
            return !Parse(text, out var plain) ? null
                : Signed(Math.Abs(plain), _values.GetValueOrDefault(name + "Ref")) ?? plain;
        Parse(match.Groups["degrees"].Value, out var degrees);
        Parse(match.Groups["minutes"].Value, out var minutes);
        if (match.Groups["seconds"].Success && Parse(match.Groups["seconds"].Value, out var seconds))
            minutes += seconds / 60;
        return Signed(degrees + minutes / 60, match.Groups["direction"].Value);
    }

    // Ohne Himmelsrichtung wäre das Vorzeichen geraten.
    private static double? Signed(double degrees, string? direction) => direction?.ToUpperInvariant() switch
    {
        "N" or "E" => degrees,
        "S" or "W" => -degrees,
        _ => null,
    };

    private static bool Parse(string text, out double number)
        => double.TryParse(
            text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);

    [GeneratedRegex(@"^(?:Z|[+-]\d\d:\d\d)$")]
    private static partial Regex Zone();

    [GeneratedRegex(@"^(?<day>\d{4}-\d\d-\d\d)T(?<time>\d\d:\d\d)(?<seconds>:\d\d)?(?:\.\d+)?(?<zone>Z|[+-]\d\d:\d\d)?$")]
    private static partial Regex XmpDateTime();

    [GeneratedRegex(@"^(?<degrees>\d+),(?<minutes>\d+(?:\.\d+)?)(?:,(?<seconds>\d+(?:\.\d+)?))?(?<direction>[NSEWnsew])$")]
    private static partial Regex XmpAngle();
}
