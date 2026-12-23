using System.Runtime.Loader;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Tests;

public sealed class ModuleCatalogTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void Loads_module_from_folder()
    {
        var catalog = Load([Root("good")]);

        var entry = Assert.Single(catalog.Entries);
        Assert.Equal("good", entry.Id);
        Assert.True(entry.IsActive, entry.Error);
    }

    [Fact]
    public void Contract_type_is_shared_with_host()
    {
        var entry = Assert.Single(Load([Root("good")]).Entries);

        Assert.IsAssignableFrom<IModule>(entry.Module);
    }

    [Fact]
    public void Module_assembly_uses_own_load_context()
    {
        var entry = Assert.Single(Load([Root("good")]).Entries);

        var context = AssemblyLoadContext.GetLoadContext(entry.Module!.GetType().Assembly);
        Assert.NotSame(AssemblyLoadContext.Default, context);
    }

    [Fact]
    public void Folder_without_module_is_reported()
    {
        var root = Root("good");
        Directory.CreateDirectory(Path.Combine(root, "empty"));

        var catalog = Load([root]);

        var empty = Entry(catalog, "empty");
        Assert.False(empty.IsActive);
        Assert.NotEmpty(empty.Error!);
        Assert.True(Entry(catalog, "good").IsActive);
    }

    [Fact]
    public void Failing_ConfigureServices_is_isolated()
    {
        var catalog = Load([Root("good", "throws")]);
        var services = new ServiceCollection();

        catalog.ConfigureServices(services, Config());

        Assert.False(Entry(catalog, "throws").IsActive);
        Assert.Contains("Testfehler", Entry(catalog, "throws").Error);
        Assert.True(Entry(catalog, "good").IsActive);
        Assert.Equal(["good"], services.Where(d => d.IsKeyedService).Select(d => d.ServiceKey));
    }

    [Fact]
    public void Module_TryAdd_keeps_host_registration()
    {
        var hostClock = new HostClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(hostClock);

        Load([Root("good")]).ConfigureServices(services, Config());

        using var provider = services.BuildServiceProvider();
        Assert.Same(hostClock, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void Enabled_filter_limits_modules()
    {
        var catalog = Load([Root("good", "throws")], ["good"]);

        Assert.Equal(["good"], catalog.Entries.Select(e => e.Id));
    }

    [Fact]
    public void Unknown_enabled_id_is_reported()
    {
        var catalog = Load([Root("good")], ["typo"]);

        var entry = Assert.Single(catalog.Entries);
        Assert.Equal("typo", entry.Id);
        Assert.False(entry.IsActive);
        Assert.NotEmpty(entry.Error!);
    }

    [Fact]
    public void Duplicate_id_aborts()
    {
        var first = Root("good");
        var second = Root("good");

        var error = Assert.Throws<InvalidOperationException>(() => Load([first, second]));

        Assert.Contains(Path.Combine(first, "good"), error.Message);
        Assert.Contains(Path.Combine(second, "good"), error.Message);
    }

    [Theory]
    [InlineData("me")]
    [InlineData("modules")]
    [InlineData("tokens")]
    [InlineData("core")]
    [InlineData("Foo-Bar")]
    [InlineData("1abc")]
    public void Reserved_or_invalid_id_is_reported(string id)
    {
        var entry = Assert.Single(Load([Root(id)]).Entries);

        Assert.Equal(id, entry.Id);
        Assert.False(entry.IsActive);
        Assert.Null(entry.Module);
        Assert.NotEmpty(entry.Error!);
    }

    [Fact]
    public void Id_differing_from_folder_name_is_reported()
    {
        var entry = Assert.Single(Load([Root("mismatch")]).Entries);

        Assert.False(entry.IsActive);
        Assert.Contains("other", entry.Error);
    }

    [Fact]
    public void Missing_path_is_ignored()
    {
        var catalog = Load([Path.Combine(_temp, "nope"), Root("good")]);

        Assert.True(Assert.Single(catalog.Entries).IsActive);
    }

    /// <summary>Neuer Modulpfad mit einer Kopie des Testmoduls je Ordnername.</summary>
    private string Root(params string[] folders)
    {
        var root = Path.Combine(_temp, Guid.NewGuid().ToString("n"));
        var source = Path.Combine(AppContext.BaseDirectory, "module-src", "Toolbox.TestModule");
        foreach (var folder in folders)
        {
            var target = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
        return root;
    }

    private static ModuleCatalog Load(string[] paths, string[]? enabled = null)
        => ModuleCatalog.Load(paths, enabled ?? [], NullLogger.Instance);

    private static ModuleEntry Entry(ModuleCatalog catalog, string id)
        => catalog.Entries.Single(e => e.Id == id);

    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    private sealed class HostClock : TimeProvider;
}
