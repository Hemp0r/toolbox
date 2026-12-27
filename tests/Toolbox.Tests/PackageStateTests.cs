using Toolbox.Host.Packages;

namespace Toolbox.Tests;

public sealed class PackageStateTests : IDisposable
{
    private static readonly string Hash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));

    private readonly string _folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void State_survives_a_round_trip()
    {
        var one = new InstalledVersion("1.3.2", PackageSource.Image, Hash);
        var two = new InstalledVersion("1.4.0", PackageSource.Upload, Hash);
        PackageState[] states =
        [
            new(one, null, null, false, null),
            new(two, one, "1.5.0", false, null),
            new(one, null, null, false, new PendingChange(two, DataBefore.Backup, "pre-migration-20261226-120000.db")),
            new(null, null, null, false, new PendingChange(two, DataBefore.None, null)),
            new(null, null, null, true, null),
            new(one with { Source = PackageSource.Community, Address = "https://example.com/berta/x#dev" }, null, null, false, null),
            new(null, null, null, true, null, new PackageOrigin(PackageSource.Community, "https://example.com/berta/x")),
            new(null, null, null, true, null, PackageOrigin.Image),
        ];
        Assert.Null(PackageState.Read(_folder));
        foreach (var state in states)
        {
            state.Write(_folder);
            Assert.Equal(state, PackageState.Read(_folder));
        }
        Assert.Equal(["state.json"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"removed":true,"previous":{"version":"../x","source":"image","content":"HASH"}}""")]
    [InlineData("""{"removed":true,"pending":{"data":"none"}}""")]
    [InlineData("""{"removed":true,"pending":{"data":"backup","to":{"version":"1.0.0","source":"image","content":"HASH"}}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"community","content":"HASH"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"community","content":"HASH","address":"http://example.com/x"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"community","content":"HASH","address":"https://EXAMPLE.com/x"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"image","content":"HASH","address":"https://example.com/x"}}""")]
    [InlineData("""{"removed":true,"previous":{"version":"1.0.0","source":"community","content":"HASH"}}""")]
    [InlineData("""{"removed":true,"removedFrom":{"source":"community"}}""")]
    public void Broken_state_names_the_reason(string json)
    {
        File.WriteAllText(Path.Combine(_folder, "state.json"), json.Replace("HASH", Hash));
        Assert.Contains("state.json", Assert.Throws<PackageException>(() => PackageState.Read(_folder)).Message);
    }

    /// <summary>Beim ersten Start mit diesem Image steht noch nirgends eine Adresse.</summary>
    [Theory]
    [InlineData("""{"current":{"version":"1.0.0","source":"catalog","content":"HASH"}}""")]
    [InlineData("""{"removed":true}""")]
    public void State_without_origin_from_PR_1_is_read(string json)
    {
        File.WriteAllText(Path.Combine(_folder, "state.json"), json.Replace("HASH", Hash));
        var state = PackageState.Read(_folder)!;
        Assert.Equal((state.Removed ? null : PackageOrigin.Catalog, null), (state.Current?.Origin, state.RemovedFrom));
    }

    [Fact]
    public void Write_leaves_the_old_state_when_it_fails()
    {
        if (OperatingSystem.IsWindows())
            return;
        var old = new PackageState(new InstalledVersion("1.0.0", PackageSource.Image, Hash), null, null, false, null);
        old.Write(_folder);
        File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.ThrowsAny<Exception>(() => (old with { SkippedVersion = "2.0.0" }).Write(_folder));
        }
        finally
        {
            File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.Equal(old, PackageState.Read(_folder));
    }

    [Fact]
    public void Folder_name_tells_builds_of_a_version_apart()
        => Assert.Equal("1.4.0-0123456789ab", new InstalledVersion("1.4.0", PackageSource.Image, Hash).FolderName);

    [Fact]
    public async Task Hash_ignores_timestamps_and_order()
    {
        var one = Folder(("b.txt", "2"), ("a/c.txt", "1"));
        var two = Folder(("a/c.txt", "1"), ("b.txt", "2"));
        File.SetLastWriteTimeUtc(Path.Combine(two, "b.txt"), new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var hash = await PackageContent.HashAsync(one, Ct);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, await PackageContent.HashAsync(two, Ct));
    }

    [Fact]
    public async Task Hash_changes_with_name_and_content()
    {
        string[] folders =
        [
            Folder(("a/b", "c")), Folder(("a", "b/c")), Folder(("a/b", "d")), Folder(("a/x", "c")),
            Folder(("a/b", "c"), ("leer", "")), Folder(),
        ];
        var hashes = await Task.WhenAll(folders.Select(folder => PackageContent.HashAsync(folder, Ct)));
        Assert.Equal(hashes.Length, hashes.Distinct().Count());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Folder(params (string Name, string Content)[] files)
    {
        var folder = Path.Combine(_folder, Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        foreach (var (name, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
            File.WriteAllText(Path.Combine(folder, name), content);
        }
        return folder;
    }
}
