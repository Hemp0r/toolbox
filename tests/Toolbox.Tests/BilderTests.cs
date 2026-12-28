using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageMagick;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModelContextProtocol.Protocol;
using Toolbox.Abstractions;
using Toolbox.Module;

namespace Toolbox.Tests;

/// <summary>
/// Das Modul "bilder" im echten Kern. "gedreht.heic" stammt von macOS: 400 × 600 Pixel, blau mit rotem Rechteck oben
/// rechts, gespeichert liegend mit Drehung, dazu Aufnahmedatum, Kamera und GPS-Ort.
/// </summary>
// Nicht neben den anderen: Beide legen Ordner "toolbox-aufgabe-*" an, und hier wird nachgesehen, ob einer übrig bleibt.
[Collection("Schwere Aufgaben")]
public sealed class BilderTests(BilderTests.Toolbox toolbox) : IClassFixture<BilderTests.Toolbox>
{
    private const string Url = "/api/bilder/convert";

    public sealed class Toolbox : IDisposable
    {
        public ToolboxFactory Factory { get; } = new(["good", "bilder"]);

        public void Dispose() => Factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Heic => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "bilder", "gedreht.heic"));

    [Theory]
    [InlineData("jpeg", "image/jpeg", MagickFormat.Jpeg)]
    [InlineData("png", "image/png", MagickFormat.Png)]
    [InlineData("webp", "image/webp", MagickFormat.WebP)]
    [InlineData("PNG", "image/png", MagickFormat.Png)]
    public async Task Heic_becomes_an_upright_picture(string to, string mediaType, MagickFormat format)
    {
        using var response = await Send(Heic, to);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
        using var image = await Read(response);
        Assert.Equal(format, image.Format);
        AssertUpright(image);
    }

    /// <summary>Kameras speichern das Bild liegend und nennen die Drehung nur in den Metadaten.</summary>
    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Tiff)]
    public async Task Rotation_from_the_metadata_is_applied_once(MagickFormat format)
    {
        using var response = await Send(Turned(format), "jpeg");

        using var image = await Read(response);
        AssertUpright(image);
        // Aus TIFF gibt ImageMagick die übrigen Metadaten nicht weiter.
        if (format != MagickFormat.Tiff)
            Assert.Equal((ushort)1, image.GetExifProfile()!.GetValue(ExifTag.Orientation)!.Value);
    }

    [Fact]
    public async Task Rotation_in_the_xmp_is_reset_too()
    {
        using var source = new MagickImage(Turned(MagickFormat.Jpeg));
        source.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(
            """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6" tiff:Make="Apple"/></rdf:RDF></x:xmpmeta>
            """)));

        using var response = await Send(source.ToByteArray(MagickFormat.Jpeg), "jpeg");

        using var image = await Read(response);
        var xmp = Encoding.UTF8.GetString(image.GetXmpProfile()!.ToByteArray()!);
        Assert.Contains("tiff:Orientation=\"1\"", xmp);
        Assert.Contains("tiff:Make=\"Apple\"", xmp);
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Metadata_stays_by_default(string to)
    {
        using var response = await Send(Heic, to);

        using var image = await Read(response);
        var exif = image.GetExifProfile()!;
        Assert.Equal("2026:12:24 10:00:00", exif.GetValue(ExifTag.DateTimeOriginal)!.Value);
        Assert.Equal("Apple", exif.GetValue(ExifTag.Make)!.Value);
        Assert.NotNull(exif.GetValue(ExifTag.GPSLatitude));
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Metadata_is_removed_on_request_but_not_the_colors(string to)
    {
        using var source = new MagickImage(Turned(MagickFormat.Jpeg));
        source.SetProfile(ColorProfiles.AdobeRGB1998);
        source.Comment = "geheim";

        using var response = await Send(source.ToByteArray(MagickFormat.Jpeg), to, strip: true);

        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
        using var image = new MagickImage(bytes);
        AssertUpright(image);
        Assert.Null(image.GetExifProfile());
        Assert.Null(image.GetXmpProfile());
        Assert.NotNull(image.GetColorProfile());
        var text = Encoding.Latin1.GetString(bytes);
        Assert.DoesNotContain("geheim", text);
        Assert.DoesNotContain("Apple", text);
        // ImageMagick schreibt EXIF in PNG zusätzlich als Text, auch komprimiert.
        Assert.DoesNotContain(image.AttributeNames, name => name.StartsWith("exif:", StringComparison.Ordinal));
        Assert.DoesNotContain("GPS", text);
        Assert.DoesNotContain("exif", text);
        Assert.DoesNotContain("date:", text);
    }

    [Fact]
    public async Task Transparency_becomes_white_in_jpeg_and_stays_in_png()
    {
        using var source = new MagickImage(MagickColors.Transparent, 20, 20);
        var png = source.ToByteArray(MagickFormat.Png);

        using var jpeg = await Read(await Send(png, "jpeg"));
        using var same = await Read(await Send(png, "png"));

        AssertColor(jpeg, 10, 10, 255, 255, 255);
        using var pixels = same.GetPixels();
        Assert.Equal(0, pixels.GetPixel(10, 10).ToColor()!.A);
    }

    [Fact]
    public async Task Print_colors_become_screen_colors()
    {
        using var source = new MagickImage(MagickColors.Red, 20, 20) { ColorSpace = ColorSpace.CMYK };

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Jpeg), "png"));

        Assert.Equal(ColorSpace.sRGB, image.ColorSpace);
        using var pixels = image.GetPixels();
        var color = pixels.GetPixel(10, 10).ToColor()!;
        Assert.True(color.R > 200 && color.G < 80 && color.B < 80, color.ToString());
    }

    [Theory]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Bmp)]
    [InlineData(MagickFormat.Gif)]
    public async Task Other_inputs_work_too(MagickFormat format)
    {
        using var source = new MagickImage(MagickColors.Blue, 64, 48);

        using var image = await Read(await Send(source.ToByteArray(format), "png"));

        Assert.Equal((64u, 48u), (image.Width, image.Height));
        AssertColor(image, 30, 20, 0, 0, 255);
    }

    [Fact]
    public async Task Only_the_first_picture_of_an_animation_counts()
    {
        using var frames = new MagickImageCollection
        {
            new MagickImage(MagickColors.Blue, 20, 20), new MagickImage(MagickColors.Red, 20, 20),
        };

        using var response = await Send(frames.ToByteArray(MagickFormat.Gif), "webp");

        using var result = new MagickImageCollection(await response.Content.ReadAsByteArrayAsync(Ct));
        AssertColor(Assert.IsType<MagickImage>(Assert.Single(result)), 10, 10, 0, 0, 255);
    }

    /// <summary>Ein abgeschnittenes HEIC wäre sonst ohne Fehler ein teils grünes Bild.</summary>
    [Theory]
    [InlineData(MagickFormat.Heic)]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Tiff)]
    [InlineData(MagickFormat.Gif)]
    public async Task Cut_off_file_is_rejected(MagickFormat format)
    {
        var whole = format == MagickFormat.Heic ? Heic : Noise(format);

        await Rejects(whole[..(whole.Length * 4 / 5)], HttpStatusCode.BadRequest,
            "Die Datei ist beschädigt oder unvollständig.");
        Assert.Equal(HttpStatusCode.OK, (await Send(whole, "jpeg")).StatusCode);
    }

    /// <summary>Samsung hängt hinter das HEIC eigene Daten.</summary>
    [Fact]
    public async Task Extra_data_of_the_phone_after_the_picture_is_ignored()
    {
        using var image = await Read(await Send([.. Heic, .. "\0\0\u0001\u0002SEFHk\0\0\0SEFT"u8], "jpeg"));

        AssertUpright(image);
    }

    [Theory]
    [InlineData("hallo")]
    [InlineData("BM ist auch nur ein Text, der so anfängt.")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"9\" height=\"9\"/>")]
    [InlineData("%PDF-1.7")]
    public async Task Other_files_are_rejected(string content)
        => await Rejects(Encoding.UTF8.GetBytes(content), HttpStatusCode.UnsupportedMediaType,
            "Dieses Format geht nicht. Möglich sind: HEIC/HEIF, JPEG, PNG, WebP, AVIF, TIFF, GIF, BMP.");

    /// <summary>Ein RAW-Foto ist auch ein TIFF, ergäbe aber still nur die kleine Vorschau.</summary>
    [Fact]
    public async Task Raw_photo_is_rejected()
    {
        // Kopf, ein Eintrag: DNGVersion (0xC612), 4 Byte, 1.4.0.0.
        byte[] dng = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0xC6, 1, 0, 4, 0, 0, 0, 1, 4, 0, 0, 0, 0, 0, 0];

        using var response = await Send(dng, "jpeg");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Empty_file_is_rejected() => await Rejects([], HttpStatusCode.BadRequest, "Die Datei ist leer.");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Too_large_file_is_rejected(bool announced)
    {
        var client = await Client();
        var data = new MemoryStream(new byte[30_000_001]);
        using HttpContent body = announced ? new StreamContent(data) : new UnknownLength(data);

        using var response = await client.PostAsync($"{Url}?to=jpeg", body, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Die Anfrage ist zu groß, erlaubt sind 30 MB.", await Detail(response));
        await NextWorksAsync();
    }

    /// <summary>Wenige Byte können ein riesiges Bild ankündigen, das ausgepackt den Speicher füllt.</summary>
    [Fact]
    public async Task Too_many_pixels_are_rejected()
    {
        using var source = new MagickImage(MagickColors.Blue, 10_000, 5_001);

        await Rejects(source.ToByteArray(MagickFormat.Png), HttpStatusCode.BadRequest,
            "Das Bild hat zu viele Pixel (10000 × 5001). Erlaubt sind 50 Megapixel.");
    }

    [Fact]
    public async Task Long_panorama_does_not_fit_into_webp()
    {
        using var source = new MagickImage(MagickColors.Blue, 16_384, 10);
        var png = source.ToByteArray(MagickFormat.Png);

        using var webp = await Send(png, "webp");
        using var jpeg = await Send(png, "jpeg");

        Assert.Equal(
            "Für dieses Zielformat ist das Bild zu lang (16384 × 10). Erlaubt sind 16383 Pixel je Seite; mit PNG geht es.",
            await Detail(webp));
        Assert.Equal(HttpStatusCode.OK, jpeg.StatusCode);
    }

    /// <summary>Verkleinert wird das Bild, wie man es sieht, und nie vergrößert.</summary>
    [Theory]
    [InlineData(4000, 3000, "width=1920", 1920, 1440)]
    [InlineData(4000, 3000, "height=1500", 2000, 1500)]
    [InlineData(4000, 3000, "width=1000&height=1000", 1000, 750)]
    [InlineData(4000, 3000, "width=1000&height=1000&fit=inside", 1000, 750)]
    [InlineData(4000, 3000, "width=1000&height=1000&fit=cover", 1000, 1000)]
    [InlineData(4000, 3000, "width=4000&height=1000&fit=COVER", 4000, 1000)]
    // Der Ausschnitt geht nicht in ganzen Pixeln auf, das Ergebnis muss trotzdem genau stimmen.
    [InlineData(4000, 3000, "width=1080&height=1920&fit=cover", 1080, 1920)]
    [InlineData(3000, 2000, "width=1920&height=1080&fit=cover", 1920, 1080)]
    [InlineData(3000, 2000, "width=1920&height=200&fit=cover", 1920, 200)]
    [InlineData(1350, 500, "width=1000&height=10&fit=cover", 1000, 10)]
    [InlineData(800, 600, "width=1920", 800, 600)]
    [InlineData(800, 600, "width=1000&height=1000&fit=cover", 600, 600)]
    [InlineData(5000, 1, "width=100", 100, 1)]
    public async Task Size_can_be_reduced(int width, int height, string size, int expectedWidth, int expectedHeight)
    {
        using var source = new MagickImage(MagickColors.Blue, (uint)width, (uint)height);

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Png), "png", size: size));

        Assert.Equal(((uint)expectedWidth, (uint)expectedHeight), (image.Width, image.Height));
    }

    [Theory]
    [InlineData("width=1500", 1500, 2000)]
    [InlineData("width=1500&height=1500&fit=cover", 1500, 1500)]
    public async Task Size_counts_for_the_upright_picture(string size, int width, int height)
    {
        using var source = new MagickImage(MagickColors.Blue, 4000, 3000) { Orientation = Orientation.RightTop };
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)6);
        source.SetProfile(exif);

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Jpeg), "jpeg", size: size));

        Assert.Equal(((uint)width, (uint)height), (image.Width, image.Height));
    }

    /// <summary>Links rot, rechts grün, dazwischen ein Quadrat mit gelben Ecken und blauer Mitte.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cover_keeps_the_middle(bool shifted)
    {
        using var source = new MagickImage(MagickColors.Yellow, 800, 400);
        foreach (var (color, x, y, width, height) in new[]
        {
            (MagickColors.Red, 0, 0, 200, 400), (MagickColors.Green, 600, 0, 200, 400),
            (MagickColors.Blue, 300, 100, 200, 200),
        })
        {
            using var part = new MagickImage(color, (uint)width, (uint)height);
            source.Composite(part, x, y, CompositeOperator.Over);
        }
        // PNG kann eine Lage auf einer größeren Fläche nennen; sie darf den Ausschnitt nicht verschieben.
        if (shifted)
            source.Page = new MagickGeometry(150, 50, 1200, 900);

        using var image = await Read(
            await Send(source.ToByteArray(MagickFormat.Png), "png", size: "width=200&height=200&fit=cover"));

        Assert.Equal((200u, 200u), (image.Width, image.Height));
        AssertColor(image, 100, 100, 0, 0, 255);
        foreach (var (x, y) in new[] { (2, 2), (197, 2), (2, 197), (197, 197) })
            AssertColor(image, x, y, 255, 255, 0);
    }

    /// <summary>Schwarz-Weiß und Farbpalette kennen keine Zwischentöne, das verkleinerte Bild braucht sie.</summary>
    [Fact]
    public async Task Reduced_black_and_white_gets_gray_edges()
    {
        using var source = new MagickImage(MagickColors.White, 300, 300);
        using var bar = new MagickImage(MagickColors.Black, 100, 300);
        source.Composite(bar, 0, 0, CompositeOperator.Over);
        source.ColorType = ColorType.Bilevel;

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Png), "png", size: "width=50"));

        using var pixels = image.GetPixels();
        var values = Enumerable.Range(0, 50).Select(x => (int)pixels.GetPixel(x, 25).ToColor()!.R).ToList();
        Assert.Contains(values, value => value is > 20 and < 235);
    }

    /// <summary>Hier passen Bild, Zwischenschritt und Ergebnis nicht zusammen in den erlaubten Speicher.</summary>
    [Fact]
    public async Task Huge_transparent_picture_can_be_made_a_little_smaller()
    {
        using var source = new MagickImage(new MagickColor(0, 0, 255, 128), 8000, 6000);
        // Mit bis zu 256 Farben speicherte es ImageMagick als Farbpalette.
        using var colors = new MagickImage("gradient:red-yellow", 10, 1000);
        source.Composite(colors, 0, 0, CompositeOperator.Over);

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Png), "png", size: "width=7000"));

        Assert.Equal((7000u, 5250u), (image.Width, image.Height));
        AssertColor(image, 3500, 2600, 0, 0, 255);
        using var pixels = image.GetPixels();
        Assert.InRange(pixels.GetPixel(3500, 2600).ToColor()!.A, 126, 130);
    }

    [Fact]
    public async Task Huge_picture_with_a_palette_can_be_made_a_little_smaller()
    {
        using var source = new MagickImage(MagickColors.Blue, 8000, 6000);

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Png), "jpeg", size: "width=7500"));

        Assert.Equal((7500u, 5625u), (image.Width, image.Height));
        AssertColor(image, 3000, 2600, 0, 0, 255);
    }

    /// <summary>Etwa ein Bildschirmfoto mit wenigen Farben. Auch PNG mit Palette muss wieder PNG werden können.</summary>
    [Theory]
    [InlineData(255)]
    [InlineData(128)]
    public async Task Huge_picture_with_a_palette_can_stay_png(int alpha)
    {
        using var source = new MagickImage(new MagickColor(0, 0, 255, (byte)alpha), 8000, 6000);

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Png), "png"));

        Assert.Equal((8000u, 6000u), (image.Width, image.Height));
        AssertColor(image, 3000, 2600, 0, 0, 255);
    }

    [Fact]
    public async Task Limit_of_the_format_counts_for_the_result()
    {
        using var source = new MagickImage(MagickColors.Blue, 20_000, 100);
        var png = source.ToByteArray(MagickFormat.Png);

        using var image = await Read(await Send(png, "webp", size: "width=1000"));
        using var tooLong = await Send(png, "webp", size: "width=17000");

        Assert.Equal((1000u, 5u), (image.Width, image.Height));
        Assert.Equal(
            "Für dieses Zielformat ist das Bild zu lang (17000 × 85). Erlaubt sind 16383 Pixel je Seite; mit PNG geht es.",
            await Detail(tooLong));
    }

    [Fact]
    public async Task Metadata_that_stays_names_the_new_size()
    {
        using var source = new MagickImage(MagickColors.Blue, 400, 300) { Orientation = Orientation.RightTop };
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)6);
        exif.SetValue(ExifTag.Make, "Apple");
        exif.SetValue(ExifTag.PixelXDimension, new Number(400u));
        exif.SetValue(ExifTag.PixelYDimension, new Number(300u));
        source.SetProfile(exif);
        source.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(
            """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" xmlns:exif="http://ns.adobe.com/exif/1.0/" tiff:ImageWidth="400" tiff:Make="Apple" exif:PixelXDimension="400"><exif:PixelYDimension>300</exif:PixelYDimension></rdf:Description></rdf:RDF></x:xmpmeta>
            """)));

        using var image = await Read(await Send(source.ToByteArray(MagickFormat.Jpeg), "jpeg", size: "width=150"));

        Assert.Equal((150u, 200u), (image.Width, image.Height));
        var result = image.GetExifProfile()!;
        Assert.Equal(150u, (uint)result.GetValue(ExifTag.PixelXDimension)!.Value);
        Assert.Equal(200u, (uint)result.GetValue(ExifTag.PixelYDimension)!.Value);
        Assert.Equal("Apple", result.GetValue(ExifTag.Make)!.Value);
        // Was vorher nicht dastand, kommt nicht dazu.
        Assert.Null(result.GetValue(ExifTag.ImageWidth));
        var xmp = Encoding.UTF8.GetString(image.GetXmpProfile()!.ToByteArray()!);
        Assert.Contains("tiff:ImageWidth=\"150\"", xmp);
        Assert.Contains("exif:PixelXDimension=\"150\"", xmp);
        Assert.Contains("<exif:PixelYDimension>200<", xmp);
    }

    [Theory]
    [InlineData("width=0", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("height=-1", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("width=100&height=50001", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("width=abc", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("fit=cover", "Zum Zuschneiden braucht es Breite und Höhe.")]
    [InlineData("width=100&fit=cover", "Zum Zuschneiden braucht es Breite und Höhe.")]
    [InlineData("width=100&fit=x", "Unbekannt: fit. Möglich sind: inside, cover.")]
    [InlineData("width=100&fit=1", "Unbekannt: fit. Möglich sind: inside, cover.")]
    public async Task Bad_size_is_rejected(string size, string message)
    {
        using var response = await Send(Heic, "jpeg", size: size);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        // Betrifft es genau eine Angabe, steht die Meldung wie bei "to" unter deren Namen.
        Assert.Equal(message, problem.TryGetProperty("errors", out var errors)
            ? Assert.Single(errors.EnumerateObject()).Value[0].GetString()
            : problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("?to=svg")]
    [InlineData("")]
    public async Task Unknown_target_is_rejected(string query)
    {
        var client = await Client();

        using var response = await client.PostAsync($"{Url}{query}", new ByteArrayContent(Heic), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Möglich sind: jpeg, png, webp.", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Bad_files_do_not_hold_up_others_sent_at_the_same_time()
    {
        var client = await Client();
        byte[][] files = [Heic, Heic[..^50], Heic, "hallo"u8.ToArray(), Heic];

        var responses = await Task.WhenAll(
            files.Select(file => client.PostAsync($"{Url}?to=png", new ByteArrayContent(file), Ct)));

        Assert.Equal(
            [
                HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.UnsupportedMediaType,
                HttpStatusCode.OK,
            ],
            responses.Select(r => r.StatusCode));
    }

    [Fact]
    public async Task Cancelled_upload_leaves_no_files_and_does_not_block_the_next()
    {
        static string[] Folders() => Directory.GetDirectories(Path.GetTempPath(), "toolbox-aufgabe-*");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var upload = (await Client()).PostAsync($"{Url}?to=png", new Endless(), cancel.Token);
        while (Folders().Length == 0)
            await Task.Delay(20, Ct);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload);
        await NextWorksAsync();

        Assert.Empty(Folders());
    }

    /// <summary>Kam eine Anfrage nicht ganz an, gibt der Kern den Platz erst 2 Sekunden später frei, und hier steht die Uhr sonst still.</summary>
    private async Task NextWorksAsync()
    {
        var next = Send(Heic, "png");
        while (await Task.WhenAny(next, Task.Delay(1000, Ct)) != next)
            toolbox.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
        using var response = await next;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Agent_learns_formats_and_limits()
    {
        await using var agent = await toolbox.Factory.CreateMcpClient("anna", "bilder", write: false);

        var tools = await agent.ListToolsAsync(cancellationToken: Ct);
        var result = await agent.CallToolAsync("bilder_formats", cancellationToken: Ct);

        Assert.Equal("bilder_formats", Assert.Single(tools).Name);
        using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Equal(["jpeg", "png", "webp"], json.RootElement.GetProperty("output").EnumerateArray().Select(o => o.GetString()));
        Assert.Contains("HEIC/HEIF", json.RootElement.GetProperty("input").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(30_000_000, json.RootElement.GetProperty("maxBytes").GetInt32());
        Assert.Equal(["inside", "cover"], json.RootElement.GetProperty("fit").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(50_000, json.RootElement.GetProperty("maxSide").GetInt32());
        Assert.Equal(["black", "pixelate"], json.RootElement.GetProperty("redact").EnumerateArray().Select(o => o.GetString()));
        Assert.Contains("pixelated", Assert.Single(tools).Description);
    }

    /// <summary>Fehlt eine Route unter "heavy", rechnet sie neben anderen, und die Anfrage scheitert mit 500.</summary>
    [Fact]
    public async Task Every_route_that_computes_waits_for_its_turn()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "package-modules", "bilder");
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "module.json"), Ct));
        await using var app = ModuleHost.Build(
            PackageModules.Create("bilder"),
            new ModuleSettings("bilder", "1.0.0", null, ModuleProtocol.ModeServe, "/tmp/nie-offen", "geheim", folder, folder));

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText!.StartsWith("/api/bilder/"))
            .Select(route => $"{Assert.Single(route.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)} "
                + route.RoutePattern.RawText!["/api/bilder".Length..]);

        var heavy = manifest.RootElement.TryGetProperty("heavy", out var named) ? named.EnumerateArray().Select(h => h.GetString()) : [];
        Assert.Equal(routes.Order(), heavy.Order());
    }

    /// <summary>Die Lizenzen von ImageMagick und seinen Bibliotheken verlangen, dass sie mitkommen.</summary>
    [Fact]
    public void Licenses_come_with_the_module()
        => Assert.Contains(
            "libheif",
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "package-modules", "bilder", "Magick.NET-Notice.txt")));

    [Fact]
    public async Task Requires_a_token_for_this_module()
    {
        var other = await toolbox.Factory.CreateTokenClient("anna", "good");

        using var anonymous = await toolbox.Factory.CreateAnonymousClient()
            .PostAsync($"{Url}?to=png", new ByteArrayContent(Heic), Ct);
        using var forbidden = await other.PostAsync($"{Url}?to=png", new ByteArrayContent(Heic), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private Task<HttpClient> Client() => toolbox.Factory.CreateTokenClient("anna", "bilder");

    private async Task<HttpResponseMessage> Send(byte[] file, string to, bool strip = false, string? size = null)
        => await (await Client()).PostAsync(
            $"{Url}?to={to}{(strip ? "&stripMetadata=true" : "")}{(size is null ? "" : $"&{size}")}", new ByteArrayContent(file), Ct);

    private async Task Rejects(byte[] file, HttpStatusCode status, string message)
    {
        using var response = await Send(file, "jpeg");
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await Detail(response));
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    private static async Task<MagickImage> Read(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "" : await Detail(response));
        return new MagickImage(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    /// <summary>Wie "gedreht.heic", in einem anderen Format.</summary>
    private static byte[] Turned(MagickFormat format)
    {
        using var image = new MagickImage(MagickColors.Blue, 600, 400);
        using var corner = new MagickImage(MagickColors.Red, 150, 100);
        image.Composite(corner, 0, 0, CompositeOperator.Over);
        image.Orientation = Orientation.RightTop;
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)6);
        exif.SetValue(ExifTag.Make, "Apple");
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(52), new Rational(30), new Rational(0)]);
        image.SetProfile(exif);
        return image.ToByteArray(format);
    }

    private static byte[] Noise(MagickFormat format)
    {
        using var image = new MagickImage(MagickColors.Gray, 200, 200);
        image.AddNoise(NoiseType.Gaussian);
        return image.ToByteArray(format);
    }

    private static void AssertUpright(MagickImage image)
    {
        Assert.Equal((400u, 600u), (image.Width, image.Height));
        AssertColor(image, 380, 20, 255, 0, 0);
        AssertColor(image, 20, 20, 0, 0, 255);
        AssertColor(image, 20, 580, 0, 0, 255);
    }

    private static void AssertColor(MagickImage image, int x, int y, byte r, byte g, byte b)
    {
        using var pixels = image.GetPixels();
        var color = pixels.GetPixel(x, y).ToColor()!;
        Assert.True(
            Math.Abs(color.R - r) < 12 && Math.Abs(color.G - g) < 12 && Math.Abs(color.B - b) < 12,
            $"Bei {x},{y} ist {color}.");
    }

    /// <summary>Ein Upload, der nach dem ersten Stück hängen bleibt.</summary>
    private sealed class Endless : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken ct)
        {
            await stream.WriteAsync(Heic, ct);
            await stream.FlushAsync(ct);
            await Task.Delay(Timeout.Infinite, ct);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class UnknownLength(Stream data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => data.CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
