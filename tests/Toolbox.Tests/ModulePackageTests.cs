using System.IO.Compression;
using System.Text;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

public sealed class ModulePackageTests : IDisposable
{
    private const string Manifest = """
        {"contract":"1.0","id":"probe","name":"Probe","description":"Test","version":"1.2.3","run":"Probe.dll","page":"web/index.html"}
        """;

    // 130 Zeichen, aber 260 Bytes. Mehr als 255 nimmt Linux nicht.
    private const string LongName = "ääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääääää";

    private const int Regular = 0x8000;
    private const int Link = 0xA000;
    private const int Device = 0x2000;

    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private string Target => Path.Combine(_temp, "ziel");

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public async Task Package_is_unpacked()
    {
        var manifest = await Unpack(Zip(
            [.. Valid(), ("bin/tool", "x", Regular | 0b110_100_100), ("web/setuid.js", "js", Regular | 0b100_111_111_111), ("leer/", "", 0)]));

        Assert.Equal(new Version(1, 2, 3), manifest.Version);
        Assert.Equal("dll", await File.ReadAllTextAsync(Path.Combine(Target, "Probe.dll"), Ct));
        Assert.True(Directory.Exists(Path.Combine(Target, "leer")));
        if (OperatingSystem.IsWindows())
            return;
        Assert.Equal(Octal("755"), File.GetUnixFileMode(Path.Combine(Target, "bin/tool")));
        Assert.Equal(Octal("644"), File.GetUnixFileMode(Path.Combine(Target, "web/setuid.js")));
        Assert.Equal(Octal("644"), File.GetUnixFileMode(Path.Combine(Target, "Probe.dll")));
        Assert.Equal(Octal("755"), File.GetUnixFileMode(Path.Combine(Target, "web")));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/x")]
    [InlineData("a/../../x")]
    [InlineData("a/./x")]
    [InlineData("a\\x")]
    [InlineData("C:x")]
    [InlineData("a//x")]
    [InlineData("a\nb")]
    [InlineData("web/_toolbox/x")]
    [InlineData("web/" + LongName)]
    [InlineData("_TOOLBOX/x")]
    [InlineData("WEB/INDEX.HTML")]
    [InlineData("Probe.dll/x")]
    [InlineData("web")]
    [InlineData("link", Link)]
    [InlineData("device", Device)]
    public async Task Dangerous_entry_is_rejected(string name, int type = Regular)
    {
        await Assert.ThrowsAsync<PackageException>(() => Unpack(Zip([.. Valid(), (name, "x", type)])));

        Assert.False(Directory.Exists(Target));
        Assert.False(File.Exists(Path.Combine(_temp, "x")));
    }

    [Fact]
    public async Task Too_many_entries_are_rejected()
    {
        var zip = Zip([.. Valid(), .. Enumerable.Range(0, 8).Select(i => ($"f{i}", "", Regular))]);
        await Assert.ThrowsAsync<PackageException>(() => Unpack(zip, new PackageLimits(Files: 10)));
        await Unpack(zip, new PackageLimits(Files: 11));
    }

    [Fact]
    public async Task Too_many_entries_are_refused_before_reading_them()
    {
        var zip = ManyEntries(500_000, claimed: 60_000);
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var error = await Assert.ThrowsAsync<PackageException>(() => Unpack(zip));
        Assert.Contains("10000", error.Message);
        // Einmal im Speicher, wären es über 100 MB.
        Assert.InRange(GC.GetTotalAllocatedBytes(precise: true) - before, 0, 20_000_000);
    }

    [Fact]
    public async Task Count_at_the_end_is_not_trusted()
        => Assert.Contains("10000", (await Assert.ThrowsAsync<PackageException>(
            () => Unpack(ManyEntries(20_000, claimed: 5)))).Message);

    [Fact]
    public async Task Zip64_is_refused()
        => Assert.Contains("ZIP64", (await Assert.ThrowsAsync<PackageException>(
            () => Unpack(ManyEntries(5, claimed: ushort.MaxValue)))).Message);

    [Fact]
    public async Task Few_entries_with_huge_comments_are_refused()
        => Assert.Contains("zu groß", (await Assert.ThrowsAsync<PackageException>(
            () => Unpack(ManyEntries(1000, claimed: 1000, comment: 60_000)))).Message);

    /// <summary>Eine ZIP nur aus Verzeichnis und Schluss.</summary>
    private string ManyEntries(int count, int claimed, int comment = 0)
    {
        var path = Path.Combine(_temp, $"{Guid.NewGuid():n}.zip");
        using var writer = new BinaryWriter(File.Create(path));
        var entry = new byte[46 + 6 + comment];
        BitConverter.GetBytes(0x02014b50).CopyTo(entry, 0);
        entry[28] = 6;
        BitConverter.GetBytes((ushort)comment).CopyTo(entry, 32);
        for (var i = 0; i < count; i++)
        {
            Encoding.ASCII.GetBytes($"{i:000000}").CopyTo(entry, 46);
            writer.Write(entry);
        }
        writer.Write(0x06054b50);
        writer.Write(0);
        writer.Write((ushort)claimed);
        writer.Write((ushort)claimed);
        writer.Write(count * entry.Length);
        writer.Write(0);
        writer.Write((ushort)0);
        return path;
    }

    [Fact]
    public async Task Limits_apply_to_what_really_comes_out()
    {
        var zip = Zip([.. Valid(), ("bombe", new string('0', 100_000), Regular)]);
        // Beide Größenangaben zum Eintrag "bombe" auf 1 Byte fälschen.
        var bytes = await File.ReadAllBytesAsync(zip, Ct);
        var size = BitConverter.GetBytes(100_000);
        var found = 0;
        for (var i = 0; i < bytes.Length - 4; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual(size))
            {
                BitConverter.GetBytes(1).CopyTo(bytes, i);
                found++;
            }
        Assert.True(found > 0);
        await File.WriteAllBytesAsync(zip, bytes, Ct);

        await Assert.ThrowsAsync<PackageException>(() => Unpack(zip, new PackageLimits(UnpackedBytes: 50_000)));
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public async Task Total_size_is_limited()
    {
        var zip = Zip([.. Valid(), ("a", new string('0', 600), Regular), ("b", new string('0', 600), Regular)]);
        await Assert.ThrowsAsync<PackageException>(() => Unpack(zip, new PackageLimits(UnpackedBytes: 1000)));
    }

    [Fact]
    public async Task Too_large_package_is_rejected()
    {
        var zip = Zip(Valid());
        await Assert.ThrowsAsync<PackageException>(
            () => Unpack(zip, new PackageLimits(PackageBytes: new FileInfo(zip).Length - 1)));
    }

    [Fact]
    public void Limits_are_those_of_the_design()
        => Assert.Equal((200L << 20, 1L << 30, 10_000), (
            new PackageLimits().PackageBytes, new PackageLimits().UnpackedBytes, new PackageLimits().Files));

    [Theory]
    [InlineData("module.json")]
    [InlineData("Probe.dll")]
    [InlineData("web/index.html")]
    public async Task Missing_file_is_rejected(string missing)
    {
        var error = await Assert.ThrowsAsync<PackageException>(
            () => Unpack(Zip([.. Valid().Where(f => f.Name != missing)])));
        Assert.Contains(missing, error.Message);
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public async Task Existing_folder_is_not_touched()
    {
        Directory.CreateDirectory(Target);
        await File.WriteAllTextAsync(Path.Combine(Target, "alt"), "alt", Ct);

        await Assert.ThrowsAsync<PackageException>(() => Unpack(Zip(Valid())));

        Assert.Equal(["alt"], Directory.GetFileSystemEntries(Target).Select(Path.GetFileName));
    }

    [Fact]
    public async Task File_that_is_no_zip_is_rejected()
    {
        var file = Path.Combine(_temp, "paket.zip");
        await File.WriteAllTextAsync(file, "kein zip", Ct);
        await Assert.ThrowsAsync<PackageException>(() => Unpack(file));
        Assert.False(Directory.Exists(Target));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UnixFileMode Octal(string mode) => (UnixFileMode)Convert.ToInt32(mode, 8);

    private Task<ModuleManifest> Unpack(string zip, PackageLimits? limits = null)
        => ModulePackage.UnpackAsync(zip, Target, limits ?? new PackageLimits(), Ct);

    private static (string Name, string Content, int Type)[] Valid() =>
        [("module.json", Manifest, Regular), ("Probe.dll", "dll", Regular), ("web/index.html", "<p>", Regular)];

    private string Zip((string Name, string Content, int Type)[] files)
    {
        var path = Path.Combine(_temp, $"{Guid.NewGuid():n}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content, type) in files)
        {
            var entry = zip.CreateEntry(name);
            entry.ExternalAttributes = type << 16;
            using var stream = entry.Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }
}
