using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.TestModule;

/// <summary>Trägt die Modul-ID in eine Liste ein, falls der Test eine bereitstellt.</summary>
public sealed class TestCleanupTask(IServiceProvider services) : ICleanupTask
{
    public Task RunAsync(CancellationToken ct)
    {
        services.GetService<List<string>>()?.Add(TestModule.FolderName);
        return Task.CompletedTask;
    }
}
