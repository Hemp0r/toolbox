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
internal sealed record ImageMetadata(
    string Format, int Width, int Height, string? Taken, string? Camera, string? Lens, string? Exposure,
    double? Latitude, double? Longitude, string? Software, string? Artist, string? Description,
    IReadOnlyList<MetadataValue> Other);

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
        "330", "700", "33723", "34377", "34675", "37724",
    ];

    private static readonly NumberFormatInfo German = new()
    {
        NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NumberGroupSizes = [3],
    };

    /// <summary>Alles Gefundene in der Reihenfolge der Datei. Was in ein Feld kommt, fällt heraus.</summary>
    private readonly OrderedDictionary<string, string> _values = [];
    private readonly HashSet<string> _used = [];
    private readonly IExifProfile? _exif;

    private MetadataReader(MagickImage image, MagickFormat format, ArraySegment<byte> data)
    {
        // Bei TIFF stehen die Angaben in der Datei selbst, und ImageMagick gibt sie nicht als EXIF heraus.
        _exif = format == MagickFormat.Tiff ? new ExifProfile([.. "Exif\0\0"u8, .. data]) : image.GetExifProfile();
        ReadExif(format);
        ReadXmp(format == MagickFormat.Gif ? FindXmpInGif(data) : image.GetXmpProfile()?.ToByteArray());
        foreach (var value in image.GetIptcProfile()?.Values ?? [])
            Add($"IPTC:{value.Tag}", value.Value);
        foreach (var name in image.ProfileNames)
            if (name is not ("exif" or "xmp" or "iptc" or "icc" or "icm" or "gif:xmp dataxmp")
                && !(name == "8bim" && image.HasProfile("iptc")))
                Add(name.ToUpperInvariant(), Bytes(image.GetProfile(name)?.ToByteArray()?.Length ?? 0));
        ReadText(image, format);
    }

    /// <summary>
    /// Beim Überfliegen liefert ImageMagick diese Angaben nicht: bei WebP und GIF gar nicht, bei PNG nur, was vor den
    /// Bilddaten steht.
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
                (ExifDate(ExifTag.DateTimeDigitized, ExifTag.OffsetTimeDigitized), ["DateTimeDigitized", "OffsetTimeDigitized"]),
                (XmpDate("exif:DateTimeOriginal"), ["exif:DateTimeOriginal"]),
                (XmpDate("photoshop:DateCreated"), ["photoshop:DateCreated"]),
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
            []);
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
                (Iso(_exif?.GetValue(ExifTag.ISOSpeedRatings)?.Value is [var iso, ..] ? iso : null), ["ISOSpeedRatings"]),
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
            < 0.3 => $"1/{Math.Round(1 / seconds.Value).ToString("0", German)} s",
            _ => $"{seconds.Value.ToString("0.#", German)} s",
        };
        static string? Aperture(double? number) => number is null ? null : $"f/{number.Value.ToString("0.#", German)}";
        static string? Iso(double? speed) => speed > 0 ? $"ISO {speed.Value.ToString("0", German)}" : null;
        static string? Focal(double? length) => length is null ? null : $"{length.Value.ToString("0.#", German)} mm";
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
            _used.UnionWith(["exif:GPSLatitude", "exif:GPSLongitude"]);
        return exif ?? xmp;

        static bool Near(double a, double b) => Math.Abs(a - b) < 0.0001;
        static (double Latitude, double Longitude)? Location(double? latitude, double? longitude)
            => latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
                ? (Math.Round(latitude.Value, 5), Math.Round(longitude.Value, 5))
                : null;
    }

    private void ReadExif(MagickFormat format)
    {
        if (_exif is null)
            return;
        var values = _exif.Values.ToList();
        var unreadable = _exif.InvalidTags.ToList();
        foreach (var value in values)
            Add(value.Tag.ToString()!, ExifText(value));
        foreach (var tag in unreadable)
            Add(tag.ToString()!, "nicht lesbar");
        // Zeigt oft noch das Bild vor dem Bearbeiten.
        if (_exif.ThumbnailLength > 0)
            Add("Thumbnail", Bytes(_exif.ThumbnailLength));
        if (values.Count == 0 && unreadable.Count == 0 && format != MagickFormat.Tiff)
            Add("EXIF", Bytes(_exif.ToByteArray()?.Length ?? 0));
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
        double number => number.ToString("0.####", German),
        float number => number.ToString("0.####", German),
        _ => Convert.ToString(item, CultureInfo.InvariantCulture) ?? "",
    };

    private static string Fraction(double numerator, double denominator) => denominator == 0
        ? string.Create(CultureInfo.InvariantCulture, $"{numerator}/{denominator}")
        : (numerator / denominator).ToString("0.######", German);

    /// <summary>Die ersten acht Byte nennen die Zeichen, in denen der Text dahinter steht.</summary>
    private static string EncodedText(byte[] bytes)
    {
        if (bytes.Length < 8)
            return Bytes(bytes.Length);
        if (bytes.AsSpan().StartsWith("ASCII"u8))
            return Encoding.UTF8.GetString(bytes.AsSpan(8));
        if (bytes.AsSpan().StartsWith("UNICODE"u8))
            return Encoding.Unicode.GetString(bytes.AsSpan(8));
        // Viele Kameras füllen das Feld nur mit Nullen oder Leerzeichen auf.
        return bytes.AsSpan().ContainsAnyExcept((byte)0, (byte)' ') ? Bytes(bytes.Length) : "";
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
            foreach (var description in XDocument.Load(reader).Descendants(Rdf + "RDF").Elements(Rdf + "Description"))
                ReadXmp(description, "", 0);
        }
        catch (XmlException)
        {
            // Lesen lässt es sich nicht, da ist aber etwas.
            Add("XMP", Bytes(xmp.Length));
        }
    }

    /// <summary>
    /// ImageMagick zerlegt es in Blöcke, in GIF steht es aber am Stück. Dahinter folgen eine Eins und alle Byte von 255
    /// abwärts.
    /// </summary>
    private static byte[]? FindXmpInGif(ReadOnlySpan<byte> data)
    {
        var start = data.IndexOf((ReadOnlySpan<byte>)[0x21, 0xFF, 0x0B, .. "XMP DataXMP"u8]);
        if (start < 0)
            return null;
        var xmp = data[(start + 14)..];
        var end = xmp.IndexOf((ReadOnlySpan<byte>)[1, 0xFF, 0xFE, 0xFD]);
        return (end < 0 ? xmp : xmp[..end]).ToArray();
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

    /// <summary>Kommentar und Text. Bei allen anderen Namen wiederholt ImageMagick nur, was schon oben steht.</summary>
    private void ReadText(MagickImage image, MagickFormat format)
    {
        foreach (var name in image.AttributeNames)
            if (name == "comment" || format == MagickFormat.Png && !IsOwn(name) && !_values.ContainsKey(name))
                Add(name, image.GetAttribute(name));

        bool IsOwn(string name)
            => name.StartsWith("png:", StringComparison.Ordinal) || name.StartsWith("date:", StringComparison.Ordinal)
                || name.StartsWith("icc:", StringComparison.Ordinal)
                || _exif is not null && name.StartsWith("exif:", StringComparison.Ordinal);
    }

    private void Add(string name, string? value)
    {
        var text = value?.Trim('\0', ' ', '\r', '\n', '\t');
        var plain = name.StartsWith("tiff:", StringComparison.Ordinal) || name.StartsWith("exif:", StringComparison.Ordinal)
            ? name[5..]
            : name;
        if (string.IsNullOrEmpty(text) || Structure.Contains(plain))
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

    private static string Bytes(long count) => count.ToString("#,##0", German) + " Byte";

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
            // Manche Programme schreiben gleich eine Zahl mit Vorzeichen.
            return Parse(text, out var plain) ? plain : null;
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
