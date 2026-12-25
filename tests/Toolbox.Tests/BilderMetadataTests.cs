using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageMagick;

namespace Toolbox.Tests;

/// <summary>
/// Was die Toolbox in Bildern findet. "ort.heic" und "ort.tiff" stammen von macOS: Aufnahme am 14.08.2026 um 18:42 mit
/// Kamera, Belichtung und GPS-Ort in Berlin.
/// </summary>
[Collection("Schwere Aufgaben")]
public sealed class BilderMetadataTests(BilderTests.Toolbox toolbox) : IClassFixture<BilderTests.Toolbox>
{
    private const string Url = "/api/bilder/metadata";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] File(string name)
        => System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "bilder", name));

    [Theory]
    [InlineData("heic", false)]
    [InlineData("heic", true)]
    [InlineData("jpeg", false)]
    [InlineData("jpeg", true)]
    [InlineData("tiff", false)]
    public async Task Everything_important_is_found(string format, bool southWest)
    {
        var picture = format switch
        {
            "jpeg" => Picture(MagickFormat.Jpeg, image => image.SetProfile(Photo())),
            _ => File($"ort.{format}"),
        };
        if (southWest)
            picture = SouthWest(picture);

        var found = await Read(picture);

        Assert.Equal(format.ToUpperInvariant(), Text(found, "format"));
        Assert.Equal((64, 48), (found.GetProperty("width").GetInt32(), found.GetProperty("height").GetInt32()));
        Assert.Equal("2026-08-14T18:42:00+02:00", Text(found, "taken"));
        Assert.Equal("Apple iPhone 17", Text(found, "camera"));
        Assert.Equal("iPhone 17 back camera", Text(found, "lens"));
        Assert.Equal("1/120 s, f/1,8, ISO 64, 24 mm", Text(found, "exposure"));
        Assert.Equal("27.1", Text(found, "software"));
        Assert.Equal(southWest ? -52.5163 : 52.5163, found.GetProperty("latitude").GetDouble());
        Assert.Equal(southWest ? -13.3777 : 13.3777, found.GetProperty("longitude").GetDouble());
        // Was schon oben steht, kommt nicht noch einmal, und der Aufbau der Datei ist keine Angabe über das Bild.
        var other = Other(found);
        Assert.DoesNotContain(other.Keys, name => name.StartsWith("GPSL", StringComparison.Ordinal));
        Assert.DoesNotContain("Make", other.Keys);
        Assert.DoesNotContain("Orientation", other.Keys);
        Assert.DoesNotContain("StripByteCounts", other.Keys);
    }

    [Theory]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    public async Task Other_formats_work_too(MagickFormat format)
    {
        var found = await Read(Picture(format, image => image.SetProfile(Photo())));

        Assert.Equal(52.5163, found.GetProperty("latitude").GetDouble());
        Assert.Equal("Apple iPhone 17", Text(found, "camera"));
    }

    /// <summary>Breite und Höhe, wie man das Bild sieht.</summary>
    [Fact]
    public async Task Size_is_the_one_of_the_upright_picture()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            image.Orientation = Orientation.RightTop;
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(exif);
        }));

        Assert.Equal((48, 64), (found.GetProperty("width").GetInt32(), found.GetProperty("height").GetInt32()));
        AssertNothing(found);
    }

    [Theory]
    [InlineData("gedreht.heic")]
    [InlineData("ort.tiff")]
    public async Task Size_is_the_one_convert_gives(string name)
    {
        using var converted = await (await Client()).PostAsync(
            "/api/bilder/convert?to=png", new ByteArrayContent(File(name)), Ct);
        using var expected = new MagickImage(await converted.Content.ReadAsByteArrayAsync(Ct));

        var found = await Read(File(name));

        Assert.Equal(
            ((int)expected.Width, (int)expected.Height),
            (found.GetProperty("width").GetInt32(), found.GetProperty("height").GetInt32()));
    }

    [Theory]
    [InlineData("2026:08:14 18:42:00", null, "2026-08-14T18:42:00")]
    [InlineData("2026:08:14 18:42:00", "-05:30", "2026-08-14T18:42:00-05:30")]
    [InlineData("2026:08:14 18:42:00", "   :  ", "2026-08-14T18:42:00")]
    [InlineData("0000:00:00 00:00:00", null, null)]
    [InlineData("    :  :     :  :  ", null, null)]
    public async Task Date_is_taken_as_it_is(string date, string? zone, string? expected)
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.DateTimeOriginal, date);
            if (zone is not null)
                exif.SetValue(ExifTag.OffsetTimeOriginal, zone);
            image.SetProfile(exif);
        }));

        Assert.Equal(expected, Text(found, "taken"));
    }

    [Theory]
    [InlineData(1u, 8000u, "1/8000 s")]
    [InlineData(10u, 1250u, "1/125 s")]
    [InlineData(5u, 10u, "0,5 s")]
    [InlineData(30u, 1u, "30 s")]
    [InlineData(1u, 0u, null)]
    [InlineData(0u, 1u, null)]
    public async Task Exposure_is_readable(uint numerator, uint denominator, string? expected)
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.ExposureTime, new Rational(numerator, denominator, false));
            image.SetProfile(exif);
        }));

        Assert.Equal(expected, Text(found, "exposure"));
    }

    /// <summary>Ohne Empfang schreiben manche Handys einen Ort, der keiner ist.</summary>
    [Fact]
    public async Task Broken_location_is_no_location_but_still_shown()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(
                ExifTag.GPSLatitude, [new Rational(0, 0, false), new Rational(0, 0, false), new Rational(0, 0, false)]);
            image.SetProfile(exif);
        }));

        Assert.Equal(JsonValueKind.Null, found.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, found.GetProperty("longitude").ValueKind);
        Assert.Contains("GPSLatitude", Other(found).Keys);
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Tiff)]
    public async Task Xmp_alone_is_enough(MagickFormat format)
    {
        var found = await Read(Picture(format, image => image.SetProfile(Xmp(
            """
            exif:GPSLatitude="52,30.978S" exif:GPSLongitude="13,22,39.72W" exif:DateTimeOriginal="2026-08-14T18:42:00.25+02:00"
            tiff:Make="Canon" tiff:Model="Canon EOS R5" aux:Lens="RF24-70mm" xmp:CreatorTool="Lightroom" photoshop:City="Berlin"
            exif:ExposureTime="1/120" exif:FNumber="9/5" exif:FocalLength="24/1"
            """,
            """
            <dc:creator><rdf:Seq><rdf:li>Anna</rdf:li><rdf:li>Bert</rdf:li></rdf:Seq></dc:creator>
            <dc:description><rdf:Alt><rdf:li xml:lang="x-default">Am Tor</rdf:li></rdf:Alt></dc:description>
            <exif:ISOSpeedRatings><rdf:Seq><rdf:li>64</rdf:li></rdf:Seq></exif:ISOSpeedRatings>
            <xmpMM:DerivedFrom rdf:parseType="Resource"><stRef:documentID>geheime-id</stRef:documentID></xmpMM:DerivedFrom>
            """))));

        Assert.Equal(-52.5163, found.GetProperty("latitude").GetDouble());
        Assert.Equal(-13.3777, found.GetProperty("longitude").GetDouble());
        Assert.Equal("2026-08-14T18:42:00+02:00", Text(found, "taken"));
        Assert.Equal("Canon EOS R5", Text(found, "camera"));
        Assert.Equal("RF24-70mm", Text(found, "lens"));
        Assert.Equal("1/120 s, f/1,8, ISO 64, 24 mm", Text(found, "exposure"));
        Assert.Equal("Lightroom", Text(found, "software"));
        Assert.Equal("Anna, Bert", Text(found, "artist"));
        Assert.Equal("Am Tor", Text(found, "description"));
        var other = Other(found);
        Assert.Equal("Berlin", other["photoshop:City"]);
        Assert.Equal("geheime-id", other["xmpMM:DerivedFrom/stRef:documentID"]);
        Assert.DoesNotContain("exif:GPSLatitude", other.Keys);
        Assert.DoesNotContain("dc:creator", other.Keys);
    }

    /// <summary>Wer nur den ersten Ort sähe, wüsste nichts vom zweiten.</summary>
    [Fact]
    public async Task Second_location_stays_visible()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            image.SetProfile(Photo());
            image.SetProfile(Xmp("exif:GPSLatitude=\"48,8.0N\" exif:GPSLongitude=\"11,34.0E\" xmp:CreatorTool=\"27.1\"", ""));
        }));

        Assert.Equal(52.5163, found.GetProperty("latitude").GetDouble());
        Assert.Equal("48,8.0N", Other(found)["exif:GPSLatitude"]);
        // Dasselbe zweimal braucht dagegen niemand.
        Assert.DoesNotContain("xmp:CreatorTool", Other(found).Keys);
    }

    [Fact]
    public async Task Comment_and_xmp_in_png_are_found()
    {
        var other = Other(await Read(Picture(MagickFormat.Png, image =>
        {
            image.Comment = "nur für dich";
            image.SetProfile(Xmp("photoshop:City=\"Berlin\"", ""));
        })));

        Assert.Equal("nur für dich", other["comment"]);
        Assert.Equal("Berlin", other["photoshop:City"]);
    }

    /// <summary>In GIF steht XMP am Stück und nicht wie alles andere in Blöcken, vor oder hinter dem Bild.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Comment_and_xmp_in_gif_are_found(bool behindThePixels)
    {
        var gif = Picture(MagickFormat.Gif);
        var at = behindThePixels ? gif.Length - 1 : 13 + ((gif[10] & 0x80) == 0 ? 0 : 3 << ((gif[10] & 7) + 1));
        byte[] text = [.. "nur für dich"u8];
        byte[] blocks =
        [
            0x21, 0xFE, (byte)text.Length, .. text, 0,
            // Wie oft sich eine Animation wiederholt, ist keine Angabe über das Bild.
            0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0,
            0x21, 0xFF, 11, .. "GEHEIM  1.0"u8, 2, 1, 2, 0,
            0x21, 0xFF, 11, .. "XMP DataXMP"u8, .. Xmp("photoshop:City=\"Berlin\"", "").ToByteArray()!,
            1, .. Enumerable.Range(0, 256).Select(value => (byte)(255 - value)), 0,
        ];

        var other = Other(await Read([.. gif[..at], .. blocks, .. gif[at..]]));

        Assert.Equal(["GIF:GEHEIM  1.0", "comment", "photoshop:City"], other.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("nur für dich", other["comment"]);
        Assert.Equal("2 Byte", other["GIF:GEHEIM  1.0"]);
        Assert.Equal("Berlin", other["photoshop:City"]);
    }

    [Fact]
    public async Task Other_sources_are_listed()
    {
        var jpeg = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var iptc = new IptcProfile();
            iptc.SetValue(IptcTag.Caption, "Am Tor");
            iptc.SetValue(IptcTag.Byline, "Anna");
            image.SetProfile(iptc);
            image.Comment = "nur für dich";
        }));

        Assert.Equal("Am Tor", Other(jpeg)["IPTC:Caption"]);
        Assert.Equal("Anna", Other(jpeg)["IPTC:Byline"]);
        Assert.Equal("nur für dich", Other(jpeg)["comment"]);
    }

    /// <summary>PNG darf Text auch hinter die Bilddaten schreiben, und viele Programme tun das.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Text_in_png_is_found(bool behindThePixels)
    {
        var picture = WithText(
            Picture(MagickFormat.Png), behindThePixels, ("Author", "Anna"), ("Thumb::URI", "file:///home/anna/geheim.png"));

        var other = Other(await Read(picture));

        Assert.Equal("Anna", other["Author"]);
        Assert.Equal("file:///home/anna/geheim.png", other["Thumb::URI"]);
    }

    /// <summary>ImageMagick benutzt solche Namen auch selbst, hier stehen sie aber in der Datei.</summary>
    [Fact]
    public async Task Everything_in_png_is_found()
    {
        byte[] packed;
        using (var stream = new MemoryStream())
        {
            using (var zip = new ZLibStream(stream, CompressionLevel.Optimal))
                zip.Write(new byte[2_000].Select(_ => (byte)'a').ToArray());
            packed = stream.ToArray();
        }
        var other = Other(await Read(With(
            Picture(MagickFormat.Png), true,
            [.. "tIME"u8, 0x07, 0xEA, 8, 14, 18, 42, 5], [.. "tEXtdate:create\02026-08-14"u8], [.. "tEXticc:copyright\0Anna"u8],
            [.. "tEXtComment\0eins"u8], [.. "tEXtComment\0zwei"u8], [.. "zTXtLang\0\0"u8, .. packed],
            [.. "iTXtTitel\0\0\0de\0Titel\0Tür"u8], [.. "caBX"u8, .. new byte[1234]])));

        Assert.Equal("2026-08-14 18:42:05", other["tIME"]);
        Assert.Equal("2026-08-14", other["date:create"]);
        Assert.Equal("Anna", other["icc:copyright"]);
        Assert.Equal("eins, zwei", other["Comment"]);
        Assert.Equal(new string('a', 500) + "…", other["Lang"]);
        Assert.Equal("Tür", other["Titel"]);
        Assert.Equal("1.234 Byte", other["PNG:caBX"]);
        Assert.Equal(7, other.Count);
    }

    [Fact]
    public async Task Text_in_png_does_not_hide_behind_exif()
    {
        var found = await Read(WithText(
            Picture(MagickFormat.Png, image => image.SetProfile(Photo())), false,
            ("Software", "Editor B"), ("Model", "iPhone 17"), ("exif:Geheim", "Anna")));

        Assert.Equal("27.1", Text(found, "software"));
        Assert.Equal("Editor B", Other(found)["PNG:Software"]);
        Assert.Equal("Anna", Other(found)["exif:Geheim"]);
        Assert.DoesNotContain("PNG:Model", Other(found).Keys);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Comment_is_readable_in_both_byte_orders(bool bigEndian, bool mark)
    {
        var encoding = new UnicodeEncoding(bigEndian, mark);
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(
                ExifTag.UserComment,
                [.. "UNICODE\0"u8, .. mark ? encoding.GetPreamble() : [], .. encoding.GetBytes("Tor im Regen")]);
            image.SetProfile(exif);
        }));

        Assert.Equal("Tor im Regen", Other(found)["UserComment"]);
    }

    [Fact]
    public async Task Unusual_xmp_is_not_kept_quiet()
    {
        var typed = """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:e="urn:e"><e:Foto rdf:about=""><e:Autor>Anna</e:Autor></e:Foto></rdf:RDF>
            """u8.ToArray();
        var foreign = "<e:Foto xmlns:e=\"urn:e\">Anna</e:Foto>"u8.ToArray();

        Assert.Equal("Anna", Other(await Read(Picture(MagickFormat.Jpeg, i => i.SetProfile(new XmpProfile(typed)))))["e:Autor"]);
        Assert.Equal(
            $"{foreign.Length} Byte",
            Other(await Read(Picture(MagickFormat.Jpeg, i => i.SetProfile(new XmpProfile(foreign)))))["XMP"]);
    }

    [Fact]
    public async Task Broken_exif_is_not_kept_quiet()
    {
        var found = await Read(Picture(
            MagickFormat.Jpeg, image => image.SetProfile(new ImageProfile("exif", [.. "Exif\0\0kaputt, aber da"u8]))));

        Assert.Equal("21 Byte", Other(found)["EXIF"]);
    }

    /// <summary>Beim Scan eines alten Fotos zählt nicht der Tag, an dem der Scanner lief.</summary>
    [Fact]
    public async Task Scan_shows_the_date_of_the_photo()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.DateTimeDigitized, "2024:01:02 03:04:05");
            image.SetProfile(exif);
            image.SetProfile(Xmp("photoshop:DateCreated=\"1985-06-01T12:00:00\"", ""));
        }));

        Assert.Equal("1985-06-01T12:00:00", Text(found, "taken"));
        Assert.Equal("2024:01:02 03:04:05", Other(found)["DateTimeDigitized"]);
    }

    [Fact]
    public async Task Tiff_says_nothing_twice()
    {
        var found = await Read(Picture(MagickFormat.Tiff, image =>
        {
            image.SetProfile(Xmp("photoshop:City=\"Berlin\"", ""));
            image.Comment = "Am Tor";
        }));

        Assert.Equal("Am Tor", Text(found, "description"));
        Assert.Equal(["photoshop:City"], Other(found).Keys);
    }

    [Fact]
    public async Task Very_high_iso_and_very_open_apertures_are_right()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.ISOSpeedRatings, [ushort.MaxValue]);
            exif.SetValue(ExifTag.RecommendedExposureIndex, 102_400u);
            exif.SetValue(ExifTag.FNumber, new Rational(95, 100));
            image.SetProfile(exif);
        }));

        Assert.Equal("f/0,95, ISO 102400", Text(found, "exposure"));
    }

    [Fact]
    public async Task Direction_beside_a_plain_number_counts()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image => image.SetProfile(Xmp(
            """
            exif:GPSLatitude="33.8568" exif:GPSLatitudeRef="S" exif:GPSLongitude="-70.5" exif:GPSLongitudeRef="W"
            """, ""))));

        Assert.Equal((-33.8568, -70.5), (found.GetProperty("latitude").GetDouble(), found.GetProperty("longitude").GetDouble()));
        Assert.Empty(Other(found));
    }

    /// <summary>Darin steckt oft eine Vorschau, die das Bild noch vor dem Bearbeiten zeigt.</summary>
    [Fact]
    public async Task Photoshop_data_beside_iptc_is_listed()
    {
        byte[] preview = [.. "8BIM"u8, 0x04, 0x0C, 0, 0, 0, 0, 0, 4, 1, 2, 3, 4];
        byte[] iptc = [.. "8BIM"u8, 0x04, 0x04, 0, 0, 0, 0, 0, 10, 0x1C, 2, 120, 0, 5, .. "Titel"u8];

        var both = Other(await Read(Picture(
            MagickFormat.Jpeg, image => image.SetProfile(new EightBimProfile([.. preview, .. iptc])))));
        var single = Other(await Read(Picture(MagickFormat.Jpeg, image => image.SetProfile(new EightBimProfile(iptc)))));

        Assert.Equal("Titel", both["IPTC:Caption"]);
        Assert.Equal($"{preview.Length + iptc.Length} Byte", both["8BIM"]);
        Assert.Equal(["IPTC:Caption"], single.Keys);
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Tiff)]
    [InlineData(MagickFormat.Gif)]
    [InlineData(MagickFormat.Bmp)]
    public async Task Picture_without_metadata_has_none(MagickFormat format)
        => AssertNothing(await Read(Picture(format, image => image.SetProfile(ColorProfiles.AdobeRGB1998))));

    /// <summary>Etwa das Video eines Bewegtfotos. Es ginge sonst unbemerkt mit.</summary>
    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.Gif)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    public async Task Data_behind_the_picture_is_listed_and_goes_away(MagickFormat format)
    {
        byte[] behind = [.. "geheim"u8, 0xFF, 0xD9, .. new byte[1000], 1, 0, 0];
        byte[] picture = [.. Picture(format), .. behind];

        Assert.Equal("1.009 Byte", Assert.Single(Other(await Read(picture)), v => v.Key == "Hinter dem Bild").Value);
        AssertNothing(await Read(await Stripped(picture)));
        Assert.Equal(-1, (await Stripped(picture)).AsSpan().IndexOf("geheim"u8));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 5_000)]
    [InlineData(true, 0)]
    [InlineData(true, 5_000)]
    public async Task Preview_scans_and_padding_are_not_behind_the_picture(bool progressive, int zeros)
    {
        var exif = WithPreview(Picture(MagickFormat.Jpeg));
        var picture = Picture(MagickFormat.Jpeg, image =>
        {
            image.SetProfile(exif);
            if (progressive)
                image.Settings.Interlace = Interlace.Plane;
        });

        var other = Other(await Read([.. picture, .. new byte[zeros]]));

        Assert.Equal(["Thumbnail"], other.Keys);
    }

    [Fact]
    public async Task Old_previews_in_jpeg_are_listed_and_go_away()
    {
        var plain = Picture(MagickFormat.Jpeg);
        byte[] preview = [.. "JFXX\0"u8, 0x10, .. plain];
        byte[] picture =
            [0xFF, 0xD8, 0xFF, 0xE0, (byte)((preview.Length + 2) >> 8), (byte)(preview.Length + 2), .. preview, .. plain[2..]];

        Assert.Equal($"{preview.Length:#,##0} Byte".Replace(',', '.'), Other(await Read(picture))["JFXX"]);
        AssertNothing(await Read(await Stripped(picture)));
    }

    [Fact]
    public async Task Phone_data_in_heic_is_listed()
    {
        byte[] video = [0, 0, 0, 14, .. "mpvd"u8, .. "geheim"u8];

        Assert.Equal("14 Byte", Other(await Read([.. File("ort.heic"), .. video]))["HEIC:mpvd"]);
        Assert.Equal("6 Byte", Other(await Read([.. File("ort.heic"), .. "geheim"u8]))["Hinter dem Bild"]);
    }

    /// <summary>Beide Dateien hat macOS geschrieben.</summary>
    [Theory]
    [InlineData("vorschau.heic", "HEIC:thmb")]
    [InlineData("hdr.heic", "HEIC:auxl")]
    public async Task Small_versions_and_extra_channels_in_heic_are_listed(string file, string name)
    {
        var found = await Read(File(file));

        Assert.Equal((name, "1"), Assert.Single(Other(found).Select(v => (v.Key, v.Value))));
        // Als Bild fehlt danach nichts.
        Assert.False(found.GetProperty("onlyFirstStays").GetBoolean());
        AssertNothing(await Read(await Stripped(File(file))));
    }

    [Fact]
    public async Task Second_picture_in_heic_is_listed()
    {
        var found = await Read(File("zwei.heic"));

        Assert.True(found.GetProperty("onlyFirstStays").GetBoolean());
        Assert.Equal(("Weitere Bilder", "1"), Assert.Single(Other(found).Select(v => (v.Key, v.Value))));
    }

    /// <summary>Den Alphakanal speichert AVIF als eigenes Bild, er gehört aber dazu.</summary>
    [Fact]
    public async Task Transparency_in_avif_is_part_of_the_picture()
    {
        using var image = new MagickImage(new MagickColor(255, 0, 0, 100), 64, 48);

        AssertNothing(await Read(image.ToByteArray(MagickFormat.Avif)));
    }

    [Theory]
    [InlineData("free")]
    [InlineData("skip")]
    [InlineData("mdat")]
    public async Task Unused_blocks_in_heic_are_listed(string type)
    {
        byte[] block = [0, 0, 0, 14, .. Encoding.ASCII.GetBytes(type), .. "geheim"u8];
        byte[] empty = [0, 0, 0, 14, .. Encoding.ASCII.GetBytes(type), 0, 0, 0, 0, 0, 0];

        Assert.Equal("14 Byte", Other(await Read([.. File("gedreht.heic"), .. block]))[$"HEIC:{type}"]);
        Assert.DoesNotContain($"HEIC:{type}", Other(await Read([.. File("gedreht.heic"), .. empty])).Keys);
    }

    [Fact]
    public async Task Broken_heic_directory_does_no_harm()
    {
        var picture = File("zwei.heic");
        var random = new Random(3);
        for (var i = 0; i < 60; i++)
        {
            var broken = picture.ToArray();
            broken[random.Next(24, 300)] = (byte)random.Next(256);
            using var response = await (await Client()).PostAsync(Url, new ByteArrayContent(broken), Ct);
            // Entweder die Angaben oder eine Absage mit Begründung
            Assert.True((int)response.StatusCode < 500, await response.Content.ReadAsStringAsync(Ct));
        }
    }

    /// <summary>In jedem dieser Abschnitte kann etwas stehen, und ImageMagick nennt nur manche.</summary>
    [Fact]
    public async Task Every_application_segment_in_jpeg_is_listed()
    {
        var plain = Picture(MagickFormat.Jpeg);
        for (byte marker = 0xE0; marker <= 0xEF; marker++)
        {
            byte[] picture = [0xFF, 0xD8, 0xFF, marker, 0, 14, .. "geheim123456"u8, .. plain[2..]];

            Assert.True(Other(await Read(picture)).Count == 1, $"APP{marker - 0xE0} fehlt.");
            AssertNothing(await Read(await Stripped(picture)));
        }
    }

    [Theory]
    [InlineData("GEHM", "WEBP:GEHM")]
    [InlineData("EXIF", "WEBP:EXIF")]
    [InlineData("XMP ", "WEBP:XMP")]
    public async Task Chunks_that_programs_skip_in_webp_are_listed(string type, string name)
    {
        byte[] picture = [.. Picture(MagickFormat.WebP), .. Encoding.ASCII.GetBytes(type), 6, 0, 0, 0, .. "geheim"u8];
        BinaryPrimitives.WriteInt32LittleEndian(picture.AsSpan(4), picture.Length - 8);

        Assert.Equal((name, "6 Byte"), Assert.Single(Other(await Read(picture)).Select(v => (v.Key, v.Value))));
        AssertNothing(await Read(await Stripped(picture)));
    }

    /// <summary>Ein Eintrag darf Milliarden weitere Bilder behaupten.</summary>
    [Fact]
    public async Task Invented_number_of_pictures_in_tiff_is_limited()
    {
        var picture = Picture(MagickFormat.Tiff);
        // Hinten ein zweites Verzeichnis: 300-mal "SubIFD" mit der größten Anzahl
        var next = BitConverter.ToInt32(picture, 4);
        next += 2 + BitConverter.ToUInt16(picture, next) * 12;
        BitConverter.GetBytes(picture.Length).CopyTo(picture, next);
        byte[] entry = [0x4A, 1, 4, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
        picture = [.. picture, 0x2C, 1, .. Enumerable.Repeat(entry, 300).SelectMany(e => e), 0, 0, 0, 0];

        Assert.Equal("10.000", Other(await Read(picture))["Weitere Bilder"]);
    }

    [Theory]
    [InlineData(MagickFormat.Tiff)]
    [InlineData(MagickFormat.Gif)]
    [InlineData(MagickFormat.WebP)]
    public async Task More_pictures_are_named(MagickFormat format)
    {
        using var pages = new MagickImageCollection();
        foreach (var color in new[] { MagickColors.Red, MagickColors.Green, MagickColors.Blue })
            pages.Add(new MagickImage(color, 64, 48) { AnimationDelay = 10 });
        var picture = pages.ToByteArray(format);

        var found = await Read(picture);

        Assert.True(found.GetProperty("onlyFirstStays").GetBoolean());
        // Bei einer Animation sieht man sie ja, weitere Seiten eines TIFF zeigt kaum ein Programm.
        if (format == MagickFormat.Tiff)
            Assert.Equal("2", Assert.Single(Other(found), v => v.Key == "Weitere Bilder").Value);
        else
            AssertNothing(found);
        var stripped = await Read(await Stripped(picture));
        Assert.False(stripped.GetProperty("onlyFirstStays").GetBoolean());
        AssertNothing(stripped);
    }

    [Fact]
    public async Task Animated_png_has_more_pictures()
    {
        var found = await Read(With(Picture(MagickFormat.Png), false, [.. "acTL"u8, 0, 0, 0, 3, 0, 0, 0, 0]));

        Assert.True(found.GetProperty("onlyFirstStays").GetBoolean());
        AssertNothing(found);
    }

    /// <summary>Was "Metadaten entfernen" übrig lässt, darf hier nicht wieder auftauchen.</summary>
    [Theory]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Stripped_picture_has_none(string to) => AssertNothing(await Read(await Stripped(File("ort.heic"), to)));

    [Fact]
    public async Task Long_and_binary_values_are_shortened()
    {
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.ImageDescription, new string('a', 501));
            exif.SetValue(ExifTag.Copyright, new string('b', 500));
            exif.SetValue(ExifTag.MakerNote, new byte[1234]);
            exif.SetValue(ExifTag.UserComment, [.. "ASCII\0\0\0"u8, .. "nur für dich"u8]);
            exif.SetValue(ExifTag.XPAuthor, Encoding.Unicode.GetBytes("Änne\0"));
            image.SetProfile(exif);
        }));

        Assert.Equal(new string('a', 500) + "…", Text(found, "description"));
        var other = Other(found);
        Assert.Equal(new string('b', 500), other["Copyright"]);
        Assert.Equal("1.234 Byte", other["MakerNote"]);
        Assert.Equal("nur für dich", other["UserComment"]);
        Assert.Equal("Änne", other["XPAuthor"]);
    }

    [Fact]
    public async Task List_ends_after_300_values()
    {
        var many = string.Join(' ', Enumerable.Range(1, 400).Select(n => $"photoshop:Feld{n}=\"{n}\""));

        var found = await Read(Picture(MagickFormat.Jpeg, image => image.SetProfile(Xmp(many, ""))));

        Assert.Equal(300, found.GetProperty("other").GetArrayLength());
    }

    /// <summary>Lesen lässt es sich nicht, aber "keine Metadaten" wäre falsch.</summary>
    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///etc/passwd\">]><x>&a;</x>")]
    [InlineData("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><kaputt>")]
    public async Task Bad_xmp_breaks_nothing(string xmp)
    {
        var bytes = Encoding.UTF8.GetBytes(xmp);
        var found = await Read(Picture(MagickFormat.Jpeg, image =>
        {
            image.SetProfile(Photo());
            image.SetProfile(new XmpProfile(bytes));
        }));

        Assert.Equal("Apple iPhone 17", Text(found, "camera"));
        Assert.Equal($"{bytes.Length} Byte", Other(found)["XMP"]);
        Assert.DoesNotContain("root:", found.GetRawText());
    }

    /// <summary>Sehr tief geschachteltes XML brächte den Prozess sonst zum Absturz.</summary>
    [Fact]
    public async Task Deep_xmp_breaks_nothing()
    {
        var deep = string.Concat(Enumerable.Repeat("<dc:a>", 2_000)) + string.Concat(Enumerable.Repeat("</dc:a>", 2_000));

        var found = await Read(Picture(MagickFormat.Jpeg, image => image.SetProfile(Xmp("photoshop:City=\"Berlin\"", deep))));

        Assert.Equal("Berlin", Other(found)["photoshop:City"]);
    }

    [Fact]
    public async Task Bad_files_are_rejected_like_in_convert()
    {
        using var tooMany = new MagickImage(MagickColors.Blue, 10_000, 5_001);

        await Rejects([], HttpStatusCode.BadRequest, "Die Datei ist leer.");
        await Rejects("hallo"u8.ToArray(), HttpStatusCode.UnsupportedMediaType,
            "Dieses Format geht nicht. Möglich sind: HEIC/HEIF, JPEG, PNG, WebP, AVIF, TIFF, GIF, BMP.");
        await Rejects(File("ort.heic")[..^50], HttpStatusCode.BadRequest, "Die Datei ist beschädigt oder unvollständig.");
        await Rejects([0xFF, 0xD8, 0xFF, 0xE0, 0, 16], HttpStatusCode.BadRequest,
            "Die Datei ist beschädigt oder unvollständig.");
        await Rejects(tooMany.ToByteArray(MagickFormat.Png), HttpStatusCode.BadRequest,
            "Das Bild hat zu viele Pixel (10000 × 5001). Erlaubt sind 50 Megapixel.");
        await Rejects(new byte[30_000_001], HttpStatusCode.RequestEntityTooLarge,
            "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.");
    }

    [Fact]
    public async Task Requires_a_sign_in()
    {
        using var response = await toolbox.Factory.CreateAnonymousClient()
            .PostAsync(Url, new ByteArrayContent(File("ort.heic")), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private Task<HttpClient> Client() => toolbox.Factory.CreateTokenClient("anna", "bilder");

    private async Task<byte[]> Stripped(byte[] picture, string to = "jpeg")
    {
        using var response = await (await Client()).PostAsync(
            $"/api/bilder/convert?to={to}&stripMetadata=true", new ByteArrayContent(picture), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private async Task<JsonElement> Read(byte[] picture)
    {
        using var response = await (await Client()).PostAsync(Url, new ByteArrayContent(picture), Ct);
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {json}");
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    private async Task Rejects(byte[] picture, HttpStatusCode status, string message)
    {
        using var response = await (await Client()).PostAsync(Url, new ByteArrayContent(picture), Ct);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString());
    }

    private static string? Text(JsonElement found, string name) => found.GetProperty(name).GetString();

    private static Dictionary<string, string> Other(JsonElement found)
        => found.GetProperty("other").EnumerateArray().ToDictionary(
            value => value.GetProperty("name").GetString()!, value => value.GetProperty("value").GetString()!);

    private static void AssertNothing(JsonElement found)
    {
        foreach (var name in new[] { "taken", "camera", "lens", "exposure", "latitude", "longitude", "software", "artist", "description" })
            Assert.Equal(JsonValueKind.Null, found.GetProperty(name).ValueKind);
        Assert.Empty(Other(found));
    }

    private static byte[] Picture(MagickFormat format, Action<MagickImage>? prepare = null)
    {
        using var image = new MagickImage("gradient:red-blue", 64, 48);
        prepare?.Invoke(image);
        // Sonst schriebe ImageMagick selbst Uhrzeiten hinein.
        image.SetArtifact("png:exclude-chunk", "date,tIME");
        return image.ToByteArray(format);
    }

    /// <summary>Dieselben Angaben wie in "ort.heic".</summary>
    private static ExifProfile Photo()
    {
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Apple");
        exif.SetValue(ExifTag.Model, "iPhone 17");
        exif.SetValue(ExifTag.Software, "27.1");
        exif.SetValue(ExifTag.DateTimeOriginal, "2026:08:14 18:42:00");
        exif.SetValue(ExifTag.OffsetTimeOriginal, "+02:00");
        exif.SetValue(ExifTag.ExposureTime, new Rational(1, 120));
        exif.SetValue(ExifTag.FNumber, new Rational(9, 5));
        exif.SetValue(ExifTag.ISOSpeedRatings, [(ushort)64]);
        exif.SetValue(ExifTag.FocalLength, new Rational(24));
        exif.SetValue(ExifTag.LensModel, "iPhone 17 back camera");
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(52), new Rational(30), new Rational(5868, 100)]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        exif.SetValue(ExifTag.GPSLongitude, [new Rational(13), new Rational(22), new Rational(3972, 100)]);
        return exif;
    }

    /// <summary>Kamera "Apple" und dahinter, wie in Fotos üblich, ein kleines JPEG.</summary>
    internal static ExifProfile WithPreview(byte[] jpeg)
    {
        byte[] tiff =
        [
            .. "MM\0*"u8, 0, 0, 0, 8,
            // Hersteller, sechs Zeichen ab Byte 56, dann das zweite Verzeichnis ab Byte 26
            0, 1, 0x01, 0x0F, 0, 2, 0, 0, 0, 6, 0, 0, 0, 56, 0, 0, 0, 26,
            // Lage und Länge der Vorschau
            0, 2, 0x02, 0x01, 0, 4, 0, 0, 0, 1, 0, 0, 0, 62, 0x02, 0x02, 0, 4, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
            .. "Apple\0"u8, .. jpeg,
        ];
        BinaryPrimitives.WriteInt32BigEndian(tiff.AsSpan(48), jpeg.Length);
        return new ExifProfile([.. "Exif\0\0"u8, .. tiff]);
    }

    private static XmpProfile Xmp(string attributes, string elements) => new(Encoding.UTF8.GetBytes(
        $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about=""
        xmlns:exif="http://ns.adobe.com/exif/1.0/" xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:aux="http://ns.adobe.com/exif/1.0/aux/"
        xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/"
        xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmlns:stRef="http://ns.adobe.com/xap/1.0/sType/ResourceRef#"
        {attributes}>{elements}</rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    /// <summary>Tauscht im EXIF nur die Himmelsrichtungen aus, denn HEIC lässt sich hier nicht schreiben.</summary>
    private static byte[] SouthWest(byte[] picture)
    {
        foreach (var (tag, from, to) in new[] { (1, 'N', 'S'), (3, 'E', 'W') })
        {
            byte[] big = [0, (byte)tag, 0, 2, 0, 0, 0, 2, (byte)from];
            byte[] little = [(byte)tag, 0, 2, 0, 2, 0, 0, 0, (byte)from];
            var at = Math.Max(picture.AsSpan().IndexOf(big), picture.AsSpan().IndexOf(little));
            Assert.True(at >= 0);
            picture[at + 8] = (byte)to;
        }
        return picture;
    }

    private static byte[] WithText(byte[] png, bool behindThePixels, params (string Key, string Text)[] texts)
        => With(png, behindThePixels, [.. texts.Select(text => Encoding.Latin1.GetBytes($"tEXt{text.Key}\0{text.Text}"))]);

    /// <param name="chunks">Je Abschnitt die vier Buchstaben und sein Inhalt.</param>
    private static byte[] With(byte[] png, bool behindThePixels, params byte[][] chunks)
    {
        var at = png.AsSpan().IndexOf(behindThePixels ? "IEND"u8 : "IDAT"u8) - 4;
        return [.. png[..at], .. chunks.SelectMany(Chunk), .. png[at..]];
    }

    private static byte[] Chunk(byte[] content)
    {
        var crc = uint.MaxValue;
        foreach (var value in content)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) == 1 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        var chunk = new byte[content.Length + 8];
        BinaryPrimitives.WriteInt32BigEndian(chunk, content.Length - 4);
        content.CopyTo(chunk, 4);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(content.Length + 4), ~crc);
        return chunk;
    }
}
