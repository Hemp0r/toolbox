using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.Host.Share;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Das Testpaket als echter Prozess. Nur, was ein gestellter nicht zeigen kann.</summary>
public sealed class ProcessLauncherTests : IAsyncLifetime
{
    private readonly string _folder = ShortTemp.Create();
    private readonly RecordingLauncher _launcher = new();
    private readonly ModuleCatalog _catalog = ModuleCatalog.Load([], [], [], NullLogger.Instance);
    private readonly ModuleProcesses _processes;

    public ProcessLauncherTests()
        => _processes = new ModuleProcesses(_catalog, _launcher, new ModuleBackups(Path.Combine(_folder, "b"), TimeProvider.System), TimeProvider.System, NullLogger<ModuleProcesses>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _processes.StopAsync(CancellationToken.None);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Process_gets_only_what_it_needs()
    {
        Environment.SetEnvironmentVariable("AUTH__CLIENTSECRET_TEST", "geheim");
        var module = TestPackages.InstallComplete(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), "probe");

        using var lease = await _processes.AcquireAsync(_catalog, module, Ct);
        var view = (await GetAsync<ProcessView>(lease, "/api/probe/process"))!;

        string[] expected =
        [
            "DOTNET_EnableDiagnostics", "DOTNET_GCHeapHardLimit", "HOME", "MALLOC_ARENA_MAX", "PATH", "SQLITE_TMPDIR",
            "TMPDIR", "TOOLBOX_DATA", "TOOLBOX_MODE", "TOOLBOX_SECRET", "TOOLBOX_SOCKET", "TOOLBOX_TEMP",
        ];
        // TZ nur, wenn der Kern eine hat; die mit "__" setzt macOS selbst.
        Assert.Equal(expected, view.Variables.Where(name => name != "TZ" && !name.StartsWith("__")));
        Assert.EndsWith("/m/probe/packages/1.0.0-000000000000/Toolbox.TestPackage.dll", Assert.Single(view.Arguments));
        Assert.Equal((0, null), (view.Settings.Count, view.PublicUrl));
    }

    [Fact]
    public async Task Settings_and_public_address_arrive_if_there_are_any()
    {
        _launcher.Change = launch => launch with
        {
            Settings = new Dictionary<string, long> { ["maxFileMegabytes"] = 2048, ["days"] = 7 }, PublicUrl = "https://link.example.com",
        };
        var module = TestPackages.InstallComplete(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), "probe");

        using var lease = await _processes.AcquireAsync(_catalog, module, Ct);
        var view = (await GetAsync<ProcessView>(lease, "/api/probe/process"))!;

        Assert.Contains("TOOLBOX_PUBLIC_URL", view.Variables);
        Assert.Equal("""{"maxFileMegabytes":2048,"days":7}""", view.SettingsVariable);
        Assert.Equal(new Dictionary<string, long> { ["maxFileMegabytes"] = 2048, ["days"] = 7 }, view.Settings);
        Assert.Equal("https://link.example.com", view.PublicUrl);
    }

    /// <summary>Nur mit dem Recht: Ein Modul ohne öffentliche Wege braucht die Adresse nicht.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Public_address_only_reaches_modules_with_the_right(bool right)
    {
        var share = ShareSettings.Read(new ConfigurationBuilder()
            .AddInMemoryCollection([new("Share:Url", ToolboxFactory.ShareUrl)]).Build());
        var processes = new ModuleProcesses(
            _catalog, _launcher, new ModuleBackups(Path.Combine(_folder, "b"), TimeProvider.System), TimeProvider.System,
            NullLogger<ModuleProcesses>.Instance, share: share);
        try
        {
            var module = TestPackages.InstallComplete(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), "probe", json =>
            {
                if (right)
                    PublicPackage.Set(json, "GET /s/{key}");
            });
            using var lease = await processes.AcquireAsync(_catalog, module, Ct);
            var view = (await GetAsync<ProcessView>(lease, "/api/probe/process"))!;

            Assert.Equal(right, view.Variables.Contains("TOOLBOX_PUBLIC_URL"));
            Assert.Equal(right ? ToolboxFactory.ShareUrl : null, view.PublicUrl);
        }
        finally
        {
            await processes.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Stop_is_orderly_and_kill_takes_children_along()
    {
        var module = TestPackages.InstallComplete(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), "probe");
        (await _processes.AcquireAsync(_catalog, module, Ct)).Dispose();
        await _processes.StopAsync("probe", Ct);
        Assert.Equal(0, await _launcher.Last!.Exited);
        // Aufgeräumt beendet: SQLite hat nichts neben der Datenbank liegen lassen.
        Assert.Equal(["module.db"], Directory.GetFiles(module.DataFolder).Select(Path.GetFileName));

        using var lease = await _processes.AcquireAsync(_catalog, module, Ct);
        var child = await GetAsync<int>(lease, "/api/probe/child");
        _launcher.Last.Kill();
        Assert.NotEqual(0, await _launcher.Last.Exited);
        for (var i = 0; i < 100 && IsRunning(child); i++)
            await Task.Delay(20, Ct);
        Assert.False(IsRunning(child));
    }

    [Fact]
    public async Task Output_is_kept()
    {
        var module = TestPackages.InstallComplete(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), "probe");
        using var lease = await _processes.AcquireAsync(_catalog, module, Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/probe/fail");
        (await lease.Http.SendAsync(request, Ct)).Dispose();
        for (var i = 0; i < 100 && _processes.OutputOf("probe").Count == 0; i++)
            await Task.Delay(20, Ct);
        Assert.Contains(_processes.OutputOf("probe"), line => line.Contains("geheime Einzelheit"));
    }

    private sealed class RecordingLauncher : IModuleLauncher
    {
        private readonly ProcessLauncher _inner = new(ProcessStarter.None);

        public IModuleProcess? Last { get; private set; }

        public Func<ModuleLaunch, ModuleLaunch> Change { get; set; } = launch => launch;

        public IModuleProcess Start(ModuleLaunch launch, ModuleOutput output) => Last = _inner.Start(Change(launch), output);
    }

    private static async Task<T?> GetAsync<T>(ModuleLease lease, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        using var response = await lease.Http.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Ct);
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
