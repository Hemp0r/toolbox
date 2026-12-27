using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>
/// Der Server stirbt mitten in einem Auftrag. Nach dem genannten Schritt kopieren die Tests die Platte und starten auf der
/// Kopie eine zweite Toolbox, zweimal nacheinander.
/// </summary>
public sealed class InstallRecoveryTests : IDisposable
{
    private static readonly ModuleRules Everyone = new(true, true, [], []);
    private static readonly JobOwner Anna = new("anna");

    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Copy => Path.Combine(_temp, "kopie");

    private string Folder => Path.Combine(Copy, "pakete", "neu");

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Theory]
    [InlineData("package", false)]
    [InlineData("pending", false)]
    [InlineData("migrated", false)]
    [InlineData("tried", false)]
    [InlineData("switched", true)]
    [InlineData("done", true)]
    public async Task Update_is_done_or_never_happened(string step, bool updated)
    {
        await RunUntil(step, async (factory, client) =>
        {
            await Run(factory, i => i.Install(Prepare(factory, "0.9.0"), Everyone, Anna));
            await Run(factory, i => i.Update(Prepare(factory, "1.0.0"), Anna));
            (await client.PostAsync("/api/neu/notes", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();
        }, (factory, i) => i.Update(Prepare(factory, "1.1.0", 2), Anna));

        for (var round = 0; round < 2; round++)
        {
            using var second = Restart();
            var client = await second.CreateSessionClient("anna");
            Assert.Equal(updated ? "1.1.0" : "1.0.0", await client.GetStringAsync("/api/neu/version", Ct));
            var notes = await client.GetFromJsonAsync<JsonElement>("/api/neu/notes", Ct);
            Assert.Equal("bleibt", Assert.Single(notes.EnumerateArray()).GetProperty("text").GetString());

            var state = PackageState.Read(Folder)!;
            Assert.Equal((updated ? "1.0.0" : "0.9.0", null), (state.Previous!.Version, state.Pending));
            Assert.Contains("/api/neu/ping", await client.GetStringAsync("/openapi/modules/neu.json", Ct));
            AssertTidy(state.Current!.FolderName, state.Previous.FolderName);
        }
    }

    [Theory]
    [InlineData("package", false)]
    [InlineData("pending", false)]
    [InlineData("migrated", false)]
    [InlineData("tried", false)]
    [InlineData("switched", true)]
    [InlineData("done", true)]
    public async Task Install_is_done_or_never_happened(string step, bool installed)
    {
        await RunUntil(step, (_, _) => Task.CompletedTask,
            (factory, i) => i.Install(Prepare(factory, "1.0.0"), Everyone, Anna));

        for (var round = 0; round < 2; round++)
        {
            using var second = Restart();
            var client = await second.CreateSessionClient("anna");
            var response = await client.GetAsync("/api/neu/version", Ct);
            Assert.Equal(installed ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(installed, Directory.Exists(Folder));
            if (installed)
                AssertTidy(PackageState.Read(Folder)!.Current!.FolderName);
        }
    }

    [Fact]
    public async Task Interrupted_reinstall_keeps_the_old_data()
    {
        await RunUntil("tried", async (factory, client) =>
        {
            await Run(factory, i => i.Install(Prepare(factory, "1.0.0"), Everyone, Anna));
            (await client.PostAsync("/api/neu/notes", new StringContent("bleibt"), Ct)).EnsureSuccessStatusCode();
            await Run(factory, i => i.Remove("neu", deleteData: false, Anna));
        }, (factory, i) => i.Install(Prepare(factory, "1.1.0", 2), Everyone, Anna));

        using var second = Restart();
        var client = await second.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
        Assert.Equal(new PackageState(null, null, null, true, null, PackageOrigin.Image), PackageState.Read(Folder));
        await Run(second, i => i.Install(Prepare(second, "1.0.0"), Everyone, Anna));
        Assert.Contains("bleibt", await client.GetStringAsync("/api/neu/notes", Ct));
    }

    [Fact]
    public async Task Interrupted_removal_leaves_only_data()
    {
        await RunUntil("removed", (factory, _) => Run(factory, i => i.Install(Prepare(factory, "1.0.0"), Everyone, Anna)),
            (_, i) => i.Remove("neu", deleteData: true, Anna));
        Assert.True(Directory.Exists(Path.Combine(Folder, "packages")));

        using var second = Restart();
        await second.CreateSessionClient("anna");
        Assert.Null(second.Services.GetRequiredService<ModuleCatalog>().Find("neu"));
        Assert.Equal(["data", "state.json"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Without_its_backup_the_module_stays_off()
    {
        await RunUntil("migrated", (factory, _) => Run(factory, i => i.Install(Prepare(factory, "1.0.0"), Everyone, Anna)),
            (factory, i) => i.Update(Prepare(factory, "1.1.0", 2), Anna));
        var backups = Path.Combine(Copy, "data", "backups", "neu");
        Directory.Move(backups, backups + "-weg");

        for (var round = 0; round < 2; round++)
        {
            using var second = Restart();
            var client = await second.CreateSessionClient("anna");
            Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/api/neu/version", Ct)).StatusCode);
            Assert.Contains("pre-migration-", second.Services.GetRequiredService<ModuleCatalog>().Find("neu")!.Error?.ToString());
            Assert.True(File.Exists(Path.Combine(Folder, "data", "module.db")));
        }

        // Ist sie wieder da, geht es weiter.
        Directory.Move(backups + "-weg", backups);
        using var last = Restart();
        Assert.Equal("1.0.0", await (await last.CreateSessionClient("anna")).GetStringAsync("/api/neu/version", Ct));
    }

    [Fact]
    public async Task Folders_that_are_not_ours_stay()
    {
        var root = Path.Combine(_temp, "m");
        Directory.CreateDirectory(Path.Combine(root, "fremd", "data"));
        Directory.CreateDirectory(Path.Combine(root, "kaputt", "packages", "x"));
        await File.WriteAllTextAsync(Path.Combine(root, "kaputt", "state.json"), "{", Ct);
        TestPackages.Install(root, "gut");
        var before = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order().ToList();

        await InstallRecovery.RunAsync(root, Path.Combine(_temp, "b"), NullLogger.Instance);
        Assert.Equal(before, Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order());

        await InstallRecovery.RunAsync(Path.Combine(_temp, "gibt-es-nicht"), Path.Combine(_temp, "b"), NullLogger.Instance);
        Assert.False(Directory.Exists(Path.Combine(_temp, "gibt-es-nicht")));
    }

    private async Task RunUntil(
        string step, Func<ToolboxFactory, HttpClient, Task> before, Func<ToolboxFactory, ModuleInstaller, Task> job)
    {
        using var factory = new ToolboxFactory();
        await before(factory, await factory.CreateSessionClient("anna"));
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        installer.AfterStep = done =>
        {
            if (done != step)
                return;
            CopyFolder(factory.DataDirectory, Path.Combine(Copy, "data"));
            CopyFolder(factory.ModulesDirectory, Path.Combine(Copy, "pakete"));
        };
        await job(factory, installer);
        Assert.Null(installer.Job!.Error);
        Assert.True(Directory.Exists(Copy), $"Den Schritt \"{step}\" gab es nicht.");
        // Ein halb entpacktes Paket.
        Directory.CreateDirectory(Path.Combine(Copy, "pakete", ".neu", "rest", "web"));
    }

    private ToolboxFactory Restart()
        => new(dataDirectory: Path.Combine(Copy, "data")) { ModulesDirectory = Path.Combine(Copy, "pakete") };

    private void AssertTidy(params string[] versions)
    {
        Assert.Equal(versions.Order(), Directory.GetDirectories(Path.Combine(Folder, "packages")).Select(Path.GetFileName).Order());
        Assert.All(Directory.GetFiles(Path.Combine(Folder, "packages")),
            file => Assert.Contains(Path.GetFileNameWithoutExtension(file).Replace(".api", ""), versions));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
        Assert.False(Directory.Exists(Path.Combine(Copy, "pakete", ".neu")));
    }

    private static async Task Run(ToolboxFactory factory, Func<ModuleInstaller, Task> job)
    {
        var installer = factory.Services.GetRequiredService<ModuleInstaller>();
        await job(installer);
        Assert.Null(installer.Job!.Error);
    }

    private PreparedPackage Prepare(ToolboxFactory factory, string version, int dataVersion = 1)
        => factory.Services.GetRequiredService<PackageStore>().PrepareAsync(
            TestPackages.Zip(Path.Combine(_temp, "zips"), "neu", version, dataVersion), PackageOrigin.Image, NetworkReach.Anywhere, Ct).GetAwaiter().GetResult();

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }
}
