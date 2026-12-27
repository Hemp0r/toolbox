using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>
/// Was der Kern aus der Auskunft des Starters macht, hier ein Skript. Ob der echte wirklich absperrt, prüft
/// .github/module-testen.py im Image.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProtectionTests : IDisposable, ILogger
{
    private static readonly Protection Full = new(true, true, true);

    private readonly string _folder = ShortTemp.Create();
    private readonly List<(LogLevel Level, string Text)> _log = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Starter_tells_what_works()
        => Assert.Equal(new Protection(true, false, true),
            Protection.Detect(Script("""echo '{"files":true,"network":false,"signals":true}'"""), this));

    [Fact]
    public void Missing_starter_means_no_protection()
    {
        Assert.Equal(Protection.None, Protection.Detect(null, this));
        Assert.Equal(Protection.None, Protection.Detect(Path.Combine(_folder, "fehlt"), this));
        Assert.Contains(_log, entry => entry.Text.Contains("fehlt"));
    }

    [Theory]
    [InlineData("echo kaputt")]
    [InlineData("echo null")]
    [InlineData("exit 0")]
    [InlineData("""echo '{"files":true,"network":true,"signals":true}'; exit 1""")]
    [InlineData("""echo '{"files":"ja"}'""")]
    public void Broken_check_output_means_no_protection(string script)
    {
        Assert.Equal(Protection.None, Protection.Detect(Script(script), this));
        Assert.Contains(_log, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public void Without_file_protection_uploads_do_not_run()
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe", "upload");
        // Netz und Signale allein genügen nicht.
        var module = Load(new Protection(false, true, true));
        Assert.Equal(
            "Dieser Server kann Module nicht abschotten. Module aus fremden Quellen laufen nur mit Modules__AllowUnprotected=true.",
            module.Error?.ToString());
        Assert.Null(Load(new Protection(true, false, false)).Error);
    }

    [Fact]
    public void Without_file_protection_image_packages_run_with_a_warning()
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe");
        Assert.Null(Load(Protection.None).Error);
        Assert.Contains("probe", Assert.Single(_log, entry => entry.Level == LogLevel.Warning).Text);

        _log.Clear();
        Load(Full);
        Assert.DoesNotContain(_log, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Setting_allows_it()
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe", "upload");
        Assert.Null(Load(Protection.None, allowUnprotected: true).Error);
        Assert.Single(_log, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Package_without_a_process_needs_no_protection()
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe", "upload", json =>
        {
            foreach (var field in (string[])["run", "dataVersion", "cleanupHours", "heavy"])
                json.Remove(field);
        });
        Assert.Null(Load(Protection.None).Error);
    }

    [Theory]
    [InlineData(true, false, "")]
    [InlineData(true, true, "--network ")]
    [InlineData(false, false, "--unprotected ")]
    [InlineData(false, true, "--unprotected --network ")]
    public async Task Launch_arguments(bool files, bool network, string options)
    {
        TestPackages.Install(Path.Combine(_folder, "m"), "probe",
            manifest: json => json["rights"] = JsonSerializer.SerializeToNode(network ? (string[])["network"] : []));
        var protection = new Protection(files, true, true);
        var module = Load(protection);
        Directory.CreateDirectory(module.TempFolder);
        var output = new ModuleOutput("probe", NullLogger.Instance, TimeProvider.System);

        var process = new ProcessLauncher(new ProcessStarter(Script("""echo "$@" """), protection))
            .Start(new ModuleLaunch(module, "serve", "geheim"), output);

        Assert.Equal(0, await process.Exited);
        for (var i = 0; i < 100 && output.Lines.Count == 0; i++)
            await Task.Delay(20, Ct);
        var line = Assert.Single(output.Lines);
        Assert.StartsWith(
            $"{options}--package {module.PackageFolder} --write {module.DataFolder} --write {module.TempFolder} -- /", line);
        Assert.EndsWith($"dotnet {Path.Combine(module.PackageFolder, "Toolbox.TestPackage.dll")}", line);
        Assert.DoesNotContain("geheim", line);
    }

    private InstalledModule Load(Protection protection, bool allowUnprotected = false) => Assert.Single(InstalledModules.Load(
        new ModuleStorage(Path.Combine(_folder, "m"), Path.Combine(_folder, "t"), protection, allowUnprotected), this));

    private string Script(string body)
    {
        var file = Path.Combine(_folder, $"starter-{Guid.NewGuid():N}");
        File.WriteAllText(file, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => _log.Add((logLevel, formatter(state, exception)));
}
