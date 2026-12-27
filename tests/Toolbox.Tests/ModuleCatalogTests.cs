using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
        Assert.True(entry.IsActive, entry.Error?.ToString());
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
        Assert.NotEmpty(empty.Error?.ToString()!);
        Assert.True(Entry(catalog, "good").IsActive);
    }

    [Fact]
    public void Failing_ConfigureServices_is_isolated()
    {
        var catalog = Load([Root("good", "throws")]);
        var services = new ServiceCollection();

        catalog.ConfigureServices(services, Config());

        Assert.False(Entry(catalog, "throws").IsActive);
        Assert.Contains("Testfehler", Entry(catalog, "throws").Error?.ToString());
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
        Assert.NotEmpty(entry.Error?.ToString()!);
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
    [InlineData("connect")]
    [InlineData("core")]
    [InlineData("Foo-Bar")]
    [InlineData("1abc")]
    public void Reserved_or_invalid_id_is_reported(string id)
    {
        var entry = Assert.Single(Load([Root(id)]).Entries);

        Assert.Equal(id, entry.Id);
        Assert.False(entry.IsActive);
        Assert.Null(entry.Module);
        Assert.NotEmpty(entry.Error?.ToString()!);
    }

    [Fact]
    public void Id_differing_from_folder_name_is_reported()
    {
        var entry = Assert.Single(Load([Root("mismatch")]).Entries);

        Assert.False(entry.IsActive);
        Assert.Contains("other", entry.Error?.ToString());
    }

    [Fact]
    public void Missing_path_is_ignored()
    {
        var catalog = Load([Path.Combine(_temp, "nope"), Root("good")]);

        Assert.True(Assert.Single(catalog.Entries).IsActive);
    }

    [Fact]
    public void Shared_prefix_library_missing_in_kernel_loads_from_module_folder()
    {
        var root = Root("good");
        var context = ContextOf(Assert.Single(Load([root]).Entries));

        var assembly = context.LoadFromAssemblyName(new AssemblyName("Microsoft.Extensions.ModuleOnly"));

        Assert.Same(context, AssemblyLoadContext.GetLoadContext(assembly));
        // Nur das Pfadende: macOS löst den Temp-Ordner über /private auf.
        Assert.EndsWith(
            Path.Combine(Path.GetFileName(root), "good", "Microsoft.Extensions.ModuleOnly.dll"), assembly.Location);
    }

    [Fact]
    public void Shared_library_of_kernel_wins_over_module_copy()
    {
        var root = Root("good");
        var context = ContextOf(Assert.Single(Load([root]).Entries));
        Assert.True(File.Exists(Path.Combine(root, "good", "Microsoft.Extensions.KernelShared.dll")));

        var assembly = context.LoadFromAssemblyName(new AssemblyName("Microsoft.Extensions.KernelShared"));

        Assert.Same(typeof(Microsoft.Extensions.KernelShared.Marker).Assembly, assembly);
    }

    [Fact]
    public void Newer_version_than_kernel_fails_instead_of_loading_module_copy()
    {
        var context = ContextOf(Assert.Single(Load([Root("good")]).Entries));
        var newer = new AssemblyName("Microsoft.Extensions.KernelShared") { Version = new Version(9, 0, 0, 0) };

        var error = Assert.ThrowsAny<IOException>(() => context.LoadFromAssemblyName(newer));

        Assert.Contains("Toolbox provides", error.ToString());
    }

    [Fact]
    public void Module_with_hosted_service_leaves_no_registrations()
    {
        var catalog = Load([Root("good", "hosted")]);
        var services = new ServiceCollection();

        catalog.ConfigureServices(services, Config());

        Assert.False(Entry(catalog, "hosted").IsActive);
        Assert.Contains("ICleanupTask", Entry(catalog, "hosted").Error?.ToString());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Equal(["good"], services.Where(d => d.IsKeyedService).Select(d => d.ServiceKey));
    }

    [Fact]
    public void OpenApi_library_of_kernel_wins_over_module_copy()
    {
        var root = Root("good");
        var context = ContextOf(Assert.Single(Load([root]).Entries));
        Assert.True(File.Exists(Path.Combine(root, "good", "Microsoft.OpenApi.dll")));

        var assembly = context.LoadFromAssemblyName(new AssemblyName("Microsoft.OpenApi"));

        Assert.Same(typeof(Microsoft.OpenApi.OpenApiDocument).Assembly, assembly);
    }

    [Fact]
    public void Unreadable_path_is_reported_and_other_modules_load()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix-Rechte");
        using var folder = new UnreadableFolder();

        var catalog = Load([folder.Path, Root("good")]);

        Assert.True(Entry(catalog, "good").IsActive);
        var failed = Entry(catalog, folder.Path);
        Assert.False(failed.IsActive);
        Assert.NotEmpty(failed.Error?.ToString()!);
    }

    private string Root(params string[] folders) => ModuleFolders.CreateRoot(_temp, folders);

    private static ModuleCatalog Load(string[] paths, string[]? enabled = null)
        => ModuleCatalog.Load(paths, enabled ?? [], [], NullLogger.Instance);

    private static ModuleEntry Entry(ModuleCatalog catalog, string id)
        => catalog.Entries.Single(e => e.Id == id);

    private static AssemblyLoadContext ContextOf(ModuleEntry entry)
        => AssemblyLoadContext.GetLoadContext(entry.Module!.GetType().Assembly)!;

    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    private sealed class HostClock : TimeProvider;
}
