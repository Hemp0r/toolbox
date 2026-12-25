using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageMagick;

namespace Toolbox.Tests;

/// <summary>Verdeckte Stellen: Innen darf vom Original nichts übrig sein, außen ändert sich nichts.</summary>
[Collection("Schwere Aufgaben")]
public sealed class BilderRedactTests(BilderTests.Toolbox toolbox) : IClassFixture<BilderTests.Toolbox>
{
    private static readonly Color Black = new(0, 0, 0, 255);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ein Pixel, die Reihenfolge wie in den Rohdaten.</summary>
    private readonly record struct Color(byte R, byte G, byte B, byte A);

    [Fact]
    public async Task Black_covers_everything_inside_and_nothing_outside()
    {
        var picture = Noise(200, 100);

        // 20,2 bis 60,1 Pixel und 30,03 bis 50,04: beides nach außen gerundet
        using var image = await Redact(picture, "black", "10100-30030-19950-20010");

        AssertRedacted(picture, image, [(20, 30, 61, 51)]);
    }

    [Theory]
    [InlineData("0-0-100000-100000", 0, 0, 200, 100)]
    [InlineData("99999-99999-1-1", 199, 99, 200, 100)]
    [InlineData("0-50000-1-50000", 0, 50, 1, 100)]
    public async Task Areas_at_the_edge_work(string areas, int left, int top, int right, int bottom)
    {
        var picture = Noise(200, 100);

        using var image = await Redact(picture, "BLACK", areas);

        AssertRedacted(picture, image, [(left, top, right, bottom)]);
    }

    [Fact]
    public async Task Overlapping_areas_are_all_covered()
    {
        var picture = Noise(200, 100);

        using var image = await Redact(picture, "black", "10000-10000-30000-30000_20000-20000-30000-30000_20000-20000-1000-1000");

        AssertRedacted(picture, image, [(20, 10, 80, 40), (40, 20, 100, 50)]);
    }

    [Fact]
    public async Task Hundred_areas_work()
    {
        var picture = Noise(200, 100);
        var areas = Enumerable.Range(0, 100).Select(i => (X: i % 10 * 20, Y: i / 10 * 10)).ToList();

        using var image = await Redact(picture, "black", string.Join('_', areas.Select(a => $"{a.X * 500}-{a.Y * 1000}-5000-5000")));

        AssertRedacted(picture, image, [.. areas.Select(a => (a.X, a.Y, a.X + 10, a.Y + 5))]);
    }

    /// <summary>
    /// Kante 16 oder mehr, je Block der Durchschnitt. Der Rest am Rand gehört zum letzten Block, als eigener schmaler
    /// Block verriete er mehr.
    /// </summary>
    [Theory]
    [InlineData(400, 300, 400, 300, 75)]
    [InlineData(400, 300, 100, 60, 16)]
    [InlineData(60, 12, 60, 12, 16)]
    [InlineData(40, 5, 3, 2, 16)]
    public async Task Pixelate_leaves_one_average_per_block(int width, int height, int areaWidth, int areaHeight, int edge)
    {
        var picture = Noise(width, height);
        using var original = Decode(picture);
        var before = Pixels(original);

        using var image = await Redact(
            picture, "pixelate", $"0-0-{areaWidth * 100_000L / width}-{areaHeight * 100_000L / height}");

        var after = Pixels(image);
        var (columns, rows) = (Math.Max(1, areaWidth / edge), Math.Max(1, areaHeight / edge));
        Assert.InRange(Math.Min(columns, rows), 1, 4);
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                var block = (
                    from y in Enumerable.Range(row * edge, (row == rows - 1 ? areaHeight : (row + 1) * edge) - row * edge)
                    from x in Enumerable.Range(column * edge, (column == columns - 1 ? areaWidth : (column + 1) * edge) - column * edge)
                    select y * width + x).ToList();
                var color = Assert.Single(block.Select(at => after[at]).Distinct());
                Assert.Equal(255, color.A);
                Assert.InRange(color.R - block.Average(at => before[at].R), -0.51, 0.51);
                Assert.InRange(color.G - block.Average(at => before[at].G), -0.51, 0.51);
                Assert.InRange(color.B - block.Average(at => before[at].B), -0.51, 0.51);
            }
        for (var at = 0; at < before.Length; at++)
            if (at % width >= areaWidth || at / width >= areaHeight)
                Assert.Equal(before[at], after[at]);
    }

    /// <summary>
    /// Jede Stelle für sich gerechnet, hätten schmale Streifen feine Blöcke, und Text darunter bliebe lesbar.
    /// </summary>
    [Theory]
    [InlineData("0-0-100000-20000_0-20000-100000-20000_0-40000-100000-20000_0-60000-100000-20000_0-80000-100000-20000")]
    [InlineData("0-0-100000-30000_0-20000-100000-30000_0-40000-100000-40000_0-75000-100000-25000")]
    [InlineData("75000-0-25000-100000_0-0-25000-100000_50000-0-25000-100000_25000-0-25000-100000")]
    public async Task Touching_areas_are_pixelated_like_a_single_one(string areas)
    {
        var picture = Noise(400, 200);
        using var expected = await Redact(picture, "pixelate", "0-0-100000-100000");

        using var image = await Redact(picture, "pixelate", areas);

        Assert.Equal(Pixels(expected), Pixels(image));
    }

    [Fact]
    public async Task Small_gaps_do_not_make_the_blocks_finer()
    {
        var picture = Noise(400, 200);

        // Fünf Streifen von je 32 Pixeln, dazwischen 8
        using var image = await Redact(
            picture, "pixelate", string.Join('_', Enumerable.Range(0, 5).Select(i => $"0-{i * 20_000}-100000-16000")));

        var (before, after) = (Pixels(Decode(picture)), Pixels(image));
        var column = Enumerable.Range(0, 200).Where(y => y % 40 < 32).Select(y => after[y * 400]).Distinct();
        Assert.InRange(column.Count(), 1, 4);
        foreach (var y in Enumerable.Range(0, 200).Where(y => y % 40 >= 32))
            Assert.Equal(before[(y * 400)..((y + 1) * 400)], after[(y * 400)..((y + 1) * 400)]);
    }

    [Fact]
    public async Task Distant_areas_keep_their_own_blocks()
    {
        var picture = Noise(400, 200);
        using var first = await Redact(picture, "pixelate", "0-0-25000-50000");
        using var second = await Redact(first.ToByteArray(MagickFormat.Png), "pixelate", "75000-0-25000-100000");

        using var image = await Redact(picture, "pixelate", "0-0-25000-50000_75000-0-25000-100000");

        Assert.Equal(Pixels(second), Pixels(image));
    }

    /// <summary>In durchsichtigen Pixeln kann noch das alte Bild stehen, man sieht es nur nicht.</summary>
    [Theory]
    [InlineData("black", 0)]
    [InlineData("pixelate", 255)]
    public async Task Hidden_colors_under_transparency_are_gone(string mode, byte expected)
    {
        using var hidden = new MagickImage(new MagickColor(200, 30, 60, 0), 64, 64) { HasAlpha = true };
        var picture = hidden.ToByteArray(MagickFormat.Png32);
        // Sonst prüfte der Test nichts.
        Assert.Equal(new Color(200, 30, 60, 0), Pixels(Decode(picture))[0]);

        using var image = await Redact(picture, mode, "0-0-50000-100000");

        var after = Pixels(image);
        for (var at = 0; at < after.Length; at++)
            if (at % 64 < 32)
                Assert.Equal(new Color(expected, expected, expected, 255), after[at]);
            else
                Assert.Equal(0, after[at].A);
    }

    [Theory]
    [InlineData("png8", "black")]
    [InlineData("png8", "pixelate")]
    [InlineData("gif", "black")]
    [InlineData("gif", "pixelate")]
    [InlineData("gray", "black")]
    [InlineData("gray", "pixelate")]
    [InlineData("bilevel", "black")]
    [InlineData("bilevel", "pixelate")]
    public async Task Few_colors_stay_right(string kind, string mode)
    {
        using var source = Decode(Noise(64, 64));
        if (kind is "gray" or "bilevel")
            source.Grayscale();
        if (kind == "bilevel")
            source.Threshold(new Percentage(50));
        else if (kind != "gray")
            source.Quantize(new QuantizeSettings { Colors = 16, DitherMethod = DitherMethod.No });
        var picture = source.ToByteArray(kind switch
        {
            "gif" => MagickFormat.Gif, "png8" => MagickFormat.Png8, _ => MagickFormat.Png,
        });
        using var original = Decode(picture);
        var before = Pixels(original);

        using var image = await Redact(picture, mode, "0-0-25000-25000");

        var after = Pixels(image);
        var inside = Enumerable.Range(0, 64 * 64).Where(at => at % 64 < 16 && at / 64 < 16).ToList();
        var color = Assert.Single(inside.Select(at => after[at]).Distinct());
        if (mode == "black")
            Assert.Equal(Black, color);
        else
        {
            Assert.InRange(color.R - inside.Average(at => before[at].R), -0.51, 0.51);
            Assert.InRange(color.B - inside.Average(at => before[at].B), -0.51, 0.51);
        }
        foreach (var at in Enumerable.Range(0, 64 * 64).Except(inside))
            Assert.Equal(before[at], after[at]);
    }

    /// <summary>Die Farbtabelle nannte sonst noch Farben, die es nur unter der Stelle gab.</summary>
    [Theory]
    [InlineData(MagickFormat.Png8)]
    [InlineData(MagickFormat.Gif)]
    public async Task Palette_does_not_keep_covered_colors(MagickFormat format)
    {
        using var source = new MagickImage(MagickColors.White, 64, 64);
        using var secret = new MagickImage(new MagickColor(18, 52, 86), 16, 16);
        source.Composite(secret, 8, 8, CompositeOperator.Over);

        var result = await Bytes(source.ToByteArray(format), "png", "black", "12500-12500-25000-25000");

        Assert.Equal(-1, result.AsSpan().IndexOf((ReadOnlySpan<byte>)[18, 52, 86]));
        using var image = new MagickImage(result);
        Assert.Equal([Black, new Color(255, 255, 255, 255)], Pixels(image).Distinct().OrderBy(color => color.R));
    }

    /// <summary>Bei Druckfarben und Lab heißt lauter Null nicht Schwarz.</summary>
    [Theory]
    [InlineData(ColorSpace.CMYK, MagickFormat.Jpeg)]
    [InlineData(ColorSpace.CMYK, MagickFormat.Tiff)]
    [InlineData(ColorSpace.Lab, MagickFormat.Tiff)]
    public async Task Black_is_black_in_every_color_space(ColorSpace colors, MagickFormat format)
    {
        using var source = new MagickImage(MagickColors.Orange, 64, 64) { ColorSpace = colors };

        var picture = source.ToByteArray(format);
        using var converted = await (await Client()).PostAsync(
            "/api/bilder/convert?to=png&stripMetadata=true", new ByteArrayContent(picture), Ct);
        using var expected = Decode(await converted.Content.ReadAsByteArrayAsync(Ct));

        using var image = await Redact(picture, "black", "0-0-50000-100000");

        // Außen dieselben Farben wie beim Konvertieren.
        var (before, after) = (Pixels(expected), Pixels(image));
        Assert.True(before[63].R > 180, $"Außen ist {before[63]}.");
        for (var at = 0; at < after.Length; at++)
            Assert.Equal(at % 64 < 32 ? Black : before[at], after[at]);
        Assert.Equal(expected.GetColorProfile()?.ToByteArray(), image.GetColorProfile()?.ToByteArray());
    }

    /// <summary>
    /// Der ganze Weg der Seite: Die Lage stammt aus der verkleinerten Vorschau und muss im Original stimmen, egal wie das
    /// Bild gespeichert ist.
    /// </summary>
    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Tiff)]
    public async Task Area_from_the_preview_fits_for_every_rotation(MagickFormat format)
    {
        for (ushort orientation = 1; orientation <= 8; orientation++)
        {
            using var source = new MagickImage(MagickColors.Blue, 600, 400);
            using var secret = new MagickImage(MagickColors.Red, 60, 30);
            source.Composite(secret, 90, 250, CompositeOperator.Over);
            source.Orientation = (Orientation)orientation;
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, orientation);
            source.SetProfile(exif);

            await AssertPreviewFits(source.ToByteArray(format), orientation >= 5 ? (400, 600) : (600, 400));
        }
    }

    [Fact]
    public async Task Area_from_the_preview_fits_for_heic()
        => await AssertPreviewFits(
            await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "bilder", "gedreht.heic"), Ct), (400, 600));

    /// <summary>GIF darf ein Bild irgendwo auf eine größere Fläche legen.</summary>
    [Fact]
    public async Task Area_from_the_preview_fits_on_a_larger_canvas()
    {
        using var source = new MagickImage(MagickColors.Blue, 300, 200);
        using var secret = new MagickImage(MagickColors.Red, 60, 30);
        source.Composite(secret, 90, 150, CompositeOperator.Over);
        source.Page = new MagickGeometry(100, 100, 500, 500);

        await AssertPreviewFits(source.ToByteArray(MagickFormat.Gif), (300, 200));
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Nothing_but_the_color_profile_stays(string to)
    {
        using var small = new MagickImage(MagickColors.Red, 16, 16);
        var preview = small.ToByteArray(MagickFormat.Jpeg);
        using var source = new MagickImage(MagickColors.Red, 64, 48) { Comment = "geheim" };
        source.SetProfile(BilderMetadataTests.WithPreview(preview));
        source.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(
            """<x:xmpmeta xmlns:x="adobe:ns:meta/"><a exif:GPSLatitude="52,30.978N" xmlns:exif="http://ns.adobe.com/exif/1.0/"/></x:xmpmeta>""")));
        source.SetProfile(ColorProfiles.AdobeRGB1998);
        byte[] picture = [.. source.ToByteArray(MagickFormat.Jpeg), .. "geheim"u8];
        Assert.NotEqual(-1, picture.AsSpan().IndexOf(preview));

        var result = await Bytes(picture, to, "black", "0-0-100000-100000");

        Assert.Equal(-1, result.AsSpan().IndexOf(preview));
        foreach (var trace in new[] { "geheim", "Apple", "GPS", "Exif" })
            Assert.Equal(-1, result.AsSpan().IndexOf(Encoding.UTF8.GetBytes(trace)));
        using var image = new MagickImage(result);
        Assert.Equal(["icc"], image.ProfileNames);
        Assert.Null(image.Comment);
    }

    [Theory]
    [InlineData("jpeg", "image/jpeg")]
    [InlineData("png", "image/png")]
    [InlineData("webp", "image/webp")]
    public async Task Every_output_is_covered(string to, string mediaType)
    {
        using var response = await Send(Noise(128, 128), to, "black", "25000-25000-50000-50000");

        Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
        using var image = new MagickImage(await response.Content.ReadAsByteArrayAsync(Ct));
        var after = Pixels(image);
        // Am Rand mischt die Kompression die Farben von außen hinein.
        for (var y = 48; y < 80; y++)
            for (var x = 48; x < 80; x++)
                Assert.True(after[y * 128 + x] is { R: < 4, G: < 4, B: < 4, A: 255 }, $"Bei {x},{y} ist {after[y * 128 + x]}.");
    }

    /// <summary>Danach sind es so wenige Farben, dass ImageMagick für PNG eine Farbtabelle bauen will.</summary>
    [Theory]
    [InlineData("black")]
    [InlineData("pixelate")]
    public async Task Huge_picture_can_be_covered_completely(string mode)
    {
        using var source = new MagickImage(MagickColors.Red, 8000, 6000);

        using var response = await Send(source.ToByteArray(MagickFormat.Png), "png", mode, "0-0-100000-100000");

        var info = new MagickImageInfo(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((8000u, 6000u), (info.Width, info.Height));
    }

    [Theory]
    [InlineData("mode=black", "Markiere zuerst eine Stelle.")]
    [InlineData("mode=black&areas=", "Markiere zuerst eine Stelle.")]
    [InlineData("mode=black&areas=1-2-3", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1-2-3-4-5", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=a-2-3-4", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1-2-3-4_", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1--2-3-4", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1.5-2-3-4", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1-2-0-4", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=1-2-3-0", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=99999-0-2-4", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=0-99999-2-2", "Die Stellen sind ungültig.")]
    [InlineData("mode=black&areas=2147483647-0-2147483647-4", "Die Stellen sind ungültig.")]
    [InlineData("areas=1-2-3-4", "Unbekannt: mode. Möglich sind: black, pixelate.")]
    [InlineData("mode=blur&areas=1-2-3-4", "Unbekannt: mode. Möglich sind: black, pixelate.")]
    public async Task Bad_requests_are_rejected(string query, string message)
    {
        using var response = await (await Client()).PostAsync(
            $"/api/bilder/redact?to=png&{query}", new ByteArrayContent(Noise(20, 20)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, await Problem(response));
    }

    [Fact]
    public async Task More_than_100_areas_are_rejected()
    {
        using var response = await Send(
            Noise(20, 20), "png", "black", string.Join('_', Enumerable.Repeat("0-0-10-10", 101)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Mehr als 100 Stellen gehen nicht.", await Problem(response));
    }

    [Fact]
    public async Task Requires_a_sign_in()
    {
        using var response = await toolbox.Factory.CreateAnonymousClient().PostAsync(
            "/api/bilder/redact?to=png&mode=black&areas=0-0-1-1", new ByteArrayContent(Noise(20, 20)), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Die Meldung zu genau einer Angabe steht unter deren Namen.</summary>
    private static async Task<string?> Problem(HttpResponseMessage response)
        => Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").EnumerateObject())
            .Value[0].GetString();

    /// <summary>Sucht das Rote in der Vorschau, verdeckt es im Original und sucht dort noch einmal.</summary>
    private async Task AssertPreviewFits(byte[] picture, (int Width, int Height) size)
    {
        using var response = await (await Client()).PostAsync(
            "/api/bilder/convert?to=jpeg&stripMetadata=true&width=200&height=200&fit=inside", new ByteArrayContent(picture), Ct);
        using var preview = new MagickImage(await response.Content.ReadAsByteArrayAsync(Ct));
        var width = (int)preview.Width;
        var red = Pixels(preview).Index().Where(pixel => pixel.Item.R > 60).Select(pixel => (X: pixel.Index % width, Y: pixel.Index / width)).ToList();
        var (left, top, right, bottom) = (red.Min(p => p.X), red.Min(p => p.Y), red.Max(p => p.X) + 1, red.Max(p => p.Y) + 1);
        Assert.True((right - left) * (bottom - top) < Pixels(preview).Length / 10, "In der Vorschau ist zu viel rot.");
        int Part(int value, uint all) => (int)(value * 100_000L / all);

        using var image = await Redact(
            picture, "black",
            $"{Part(left, preview.Width)}-{Part(top, preview.Height)}-{Part(right - left, preview.Width)}-{Part(bottom - top, preview.Height)}");

        Assert.Equal(((uint)size.Width, (uint)size.Height), (image.Width, image.Height));
        var after = Pixels(image);
        Assert.DoesNotContain(after, color => color.R > 60);
        // Und nicht einfach alles schwarz.
        Assert.True(after.Count(color => color.B > 200) > after.Length * 0.85);
    }

    private static void AssertRedacted(byte[] picture, MagickImage image, List<(int Left, int Top, int Right, int Bottom)> areas)
    {
        using var original = Decode(picture);
        Assert.Equal((original.Width, original.Height), (image.Width, image.Height));
        var (before, after, width) = (Pixels(original), Pixels(image), (int)original.Width);
        for (var at = 0; at < before.Length; at++)
        {
            var (x, y) = (at % width, at / width);
            var inside = areas.Any(area => x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom);
            Assert.True(after[at] == (inside ? Black : before[at]), $"Bei {x},{y} ist {after[at]}, vorher {before[at]}.");
        }
    }

    private Task<HttpClient> Client() => toolbox.Factory.CreateTokenClient("anna", "bilder");

    private async Task<HttpResponseMessage> Send(byte[] picture, string to, string mode, string areas)
        => await (await Client()).PostAsync(
            $"/api/bilder/redact?to={to}&mode={mode}&areas={areas}", new ByteArrayContent(picture), Ct);

    private async Task<byte[]> Bytes(byte[] picture, string to, string mode, string areas)
    {
        using var response = await Send(picture, to, mode, areas);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private async Task<MagickImage> Redact(byte[] picture, string mode, string areas)
        => new(await Bytes(picture, "png", mode, areas));

    private static MagickImage Decode(byte[] picture) => new(picture);

    private static Color[] Pixels(MagickImage image)
    {
        using var pixels = image.GetPixels();
        return [.. pixels.ToByteArray(PixelMapping.RGBA)!.Chunk(4).Select(c => new Color(c[0], c[1], c[2], c[3]))];
    }

    /// <summary>Jedes Pixel anders, aber bei jedem Lauf gleich.</summary>
    private static byte[] Noise(int width, int height)
    {
        var raw = new byte[width * height * 3];
        new Random(7).NextBytes(raw);
        using var image = new MagickImage(raw, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGB));
        return image.ToByteArray(MagickFormat.Png);
    }
}
