using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Toolbox.Abstractions;

namespace Toolbox.TestModule;

/// <summary>Das Verhalten hängt vom Namen des Ordners ab, in dem die DLL liegt.</summary>
public sealed class TestModule : IModule
{
    internal static string FolderName { get; } =
        Path.GetFileName(Path.GetDirectoryName(typeof(TestModule).Assembly.Location))!;

    public string Id => FolderName == "mismatch" ? "other" : FolderName;

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        services.AddKeyedSingleton<object>(Id, "registered");
        services.TryAddSingleton(TimeProvider.System);

        if (Id is "good" or "badmigration")
        {
            services.AddModuleDbContext<TestDbContext>(Id);
            services.AddScoped<ICleanupTask, TestCleanupTask>();
        }

        // Fehlerhafte DbContext-Registrierungen.
        if (Id == "unknownid")
            services.AddModuleDbContext<TestDbContext>("nirgends");
        if (Id == "foreignid")
            services.AddModuleDbContext<TestDbContext>("good");
        if (Id == "wrongprefix")
            services.AddModuleDbContext<WrongPrefixDbContext>(Id);

        // Ein Hintergrunddienst, der beim Start abstürzt.
        if (Id == "hosted")
            services.AddHostedService<CrashingService>();

        if (Id == "throws")
            throw new InvalidOperationException("Testfehler in ConfigureServices");
    }

    public void MapEndpoints(RouteGroupBuilder group)
    {
        var ping = group.MapGet("/ping", () => "pong");
        group.MapGet("/reject", string () => throw new RejectedException("Testablehnung", 409));
        group.MapGet("/rejectfield", string () => throw new RejectedException("Testfeld", 400, "title"));

        // "namea" und "nameb" vergeben denselben Endpunktnamen.
        if (Id is "namea" or "nameb")
            ping.WithName("Ping");
        if (Id == "doublename")
        {
            group.MapGet("/a", () => "a").WithName("Twice");
            group.MapGet("/b", () => "b").WithName("Twice");
        }
        if (Id == "badconstraint")
            group.MapGet("/{id:gibtsnicht}", (string id) => id);

        if (Id == "anonymous")
            ping.AllowAnonymous();
        if (Id == "mapthrows")
            throw new InvalidOperationException("Testfehler in MapEndpoints");
    }

    private sealed class CrashingService : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            throw new InvalidOperationException("Testfehler im Hintergrunddienst");
        }
    }
}
