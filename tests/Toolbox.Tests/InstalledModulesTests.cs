using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

public sealed class InstalledModulesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    private string Modules => Path.Combine(_folder, "modules");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Missing_directory_is_no_error_and_is_not_created()
    {
        Assert.Empty(Load());
        Assert.False(Directory.Exists(Modules));
    }

    [Fact]
    public void Installed_module_is_described()
    {
        TestPackages.Install(Modules, "probe", "upload");
        var module = Assert.Single(Load());
        Assert.Null(module.Error);
        Assert.Equal(("probe", "Probe", PackageSource.Upload), (module.Id, module.Name.ToString(), module.Source));
        Assert.Equal(Path.Combine(Modules, "probe", "packages", TestPackages.FolderName), module.PackageFolder);
        Assert.Equal(Path.Combine(Modules, "probe", "packages", TestPackages.FolderName + ".json"), module.DescriptionFile);
        Assert.Equal(Path.Combine(Modules, "probe", "data"), module.DataFolder);
        Assert.Equal(Path.Combine(_folder, "tmp", "probe", "module.sock"), module.Socket);
    }

    [Theory]
    [InlineData("contract", "1.2", "Vertrag 1.2")]
    [InlineData("contract", "2.0", "Vertrag 2.0")]
    [InlineData("id", "andere", "andere")]
    [InlineData("version", "1.0.1", "1.0.1")]
    [InlineData("future", "x", "future")]
    public void Module_that_cannot_run_stays_with_a_reason(string field, string value, string error)
    {
        TestPackages.Install(Modules, "probe", manifest: json => json[field] = value);
        var before = Snapshot();

        var module = Assert.Single(Load());

        Assert.Equal("probe", module.Id);
        Assert.Contains(error, module.Error?.ToString());
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void An_installed_package_with_contract_1_1_is_broken_and_the_others_run()
    {
        TestPackages.Install(Modules, "alt", manifest: json => json["contract"] = "1.1");
        TestPackages.Install(Modules, "gut");
        var modules = Load();
        Assert.Equal("The module needs contract 1.1, this Toolbox has 1.0.",
            modules.Single(m => m.Id == "alt").Error!.In(CultureInfo.GetCultureInfo("en")));
        Assert.Null(modules.Single(m => m.Id == "gut").Error);
    }

    [Fact]
    public void Package_for_another_architecture_does_not_run()
    {
        var (mine, other) = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? ("arm64", "amd64") : ("amd64", "arm64");
        TestPackages.Install(Modules, "gut", manifest: json => json["arch"] = mine);
        TestPackages.Install(Modules, "schlecht", manifest: json => json["arch"] = other);
        var modules = Load();
        Assert.Null(modules.Single(m => m.Id == "gut").Error);
        Assert.Contains(other, modules.Single(m => m.Id == "schlecht").Error?.ToString());
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("{}")]
    [InlineData("""{"current":{"version":"../../x","source":"image","content":"HASH"}}""")]
    [InlineData("""{"current":{"version":"1.0","source":"image","content":"HASH"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"sonstwoher","content":"HASH"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":1,"content":"HASH"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"image","content":"../../../../x"}}""")]
    [InlineData("""{"current":{"version":"1.0.0","source":"image"}}""")]
    public void Broken_state_is_named(string state)
    {
        TestPackages.Install(Modules, "probe");
        File.WriteAllText(Path.Combine(Modules, "probe", "state.json"), state.Replace("HASH", TestPackages.Content));
        Assert.Contains("state.json", Assert.Single(Load()).Error?.ToString());
    }

    [Fact]
    public void Broken_text_in_the_manifest_does_not_stop_the_core()
    {
        TestPackages.Install(Modules, "probe");
        File.WriteAllText(Path.Combine(Modules, "probe", "packages", TestPackages.FolderName, "module.json"), """{"contract":"\ud800"}""");
        Assert.Contains("module.json", Assert.Single(Load()).Error?.ToString());
    }

    [Fact]
    public void Later_fields_in_state_are_allowed()
    {
        TestPackages.Install(Modules, "probe");
        var file = Path.Combine(Modules, "probe", "state.json");
        File.WriteAllText(file, File.ReadAllText(file)[..^1] + ""","spaeter":{"a":1}}""");
        Assert.Null(Assert.Single(Load()).Error);
    }

    [Fact]
    public void Missing_package_is_named()
    {
        TestPackages.Install(Modules, "probe");
        Directory.Delete(Path.Combine(Modules, "probe", "packages"), recursive: true);
        Assert.Contains("1.0.0", Assert.Single(Load()).Error?.ToString());
    }

    [Fact]
    public void Folders_that_are_no_module_are_skipped()
    {
        Directory.CreateDirectory(Path.Combine(Modules, "lost+found"));
        Directory.CreateDirectory(Path.Combine(Modules, "nurdaten", "data"));
        File.WriteAllText(Path.Combine(Modules, "datei"), "");
        Assert.Empty(Load());
    }

    [Fact]
    public void Folder_of_the_core_and_removed_modules_are_not_installed()
    {
        TestPackages.Install(Modules, "probe");
        TestPackages.Install(Modules, "weg");
        new PackageState(null, null, null, Removed: true, null).Write(Path.Combine(Modules, "weg"));
        Directory.CreateDirectory(Path.Combine(Modules, ".neu", "x"));
        var logs = new ListLogger();

        Assert.Equal(["probe"], InstalledModules.Load(
            new ModuleStorage(Modules, Path.Combine(_folder, "tmp"), Protection.None, AllowUnprotected: true), logs).Select(m => m.Id));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(".neu") || message.Contains("weg"));
    }

    [Fact]
    public void Id_of_a_core_module_wins()
    {
        TestPackages.Install(Modules, "good");
        var catalog = ModuleCatalog.Load(
            [ModuleFolders.CreateRoot(_folder, "good")], [], Load(), NullLogger.Instance);
        var entry = Assert.Single(catalog.Entries);
        Assert.NotNull(entry.Module);
        Assert.Null(entry.Installed);
        Assert.True(entry.IsActive);
    }

    [Theory]
    [InlineData("good")]
    [InlineData("good", "probe")]
    public void Enabled_setting_only_counts_for_core_modules(params string[] enabled)
    {
        TestPackages.Install(Modules, "probe");
        var catalog = ModuleCatalog.Load(
            [ModuleFolders.CreateRoot(_folder, "good", "other")], enabled, Load(), NullLogger.Instance);
        Assert.Equal(["good", "probe"], catalog.Entries.Select(e => e.Id).Order());
        Assert.All(catalog.Entries, entry => Assert.True(entry.IsActive));
    }

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private IReadOnlyList<InstalledModule> Load()
        => InstalledModules.Load(
            new ModuleStorage(Modules, Path.Combine(_folder, "tmp"), Protection.None, AllowUnprotected: true), NullLogger.Instance);

    private List<string> Snapshot()
        => [.. Directory.GetFiles(Modules, "*", SearchOption.AllDirectories).Order()
            .Select(file => file + File.GetLastWriteTimeUtc(file).Ticks)];
}
