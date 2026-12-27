using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>Das <c>Main</c> eines Moduls: <c>return await ModuleProgram.RunAsync(new MeinModul());</c></summary>
public static class ModuleProgram
{
    /// <returns>0, wenn alles gut ging; 2, wenn nicht die Toolbox das Programm gestartet hat; sonst 1.</returns>
    public static async Task<int> RunAsync(IModule module)
    {
        ModuleSettings settings;
        try
        {
            settings = ModuleSettings.Read();
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        try
        {
            await using var app = ModuleHost.Build(module, settings);
            if (settings.Mode == ModuleProtocol.ModeMigrate)
            {
                await ModuleHost.MigrateAsync(
                    app, settings.DataVersion ?? throw new InvalidOperationException("\"dataVersion\" is missing in module.json."),
                    CancellationToken.None);
                return 0;
            }

            StopWithTheToolbox(app.Lifetime);
            await app.RunAsync();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    /// <summary>
    /// Die Standardeingabe endet, wenn der Kern das Modul beenden will und auch, wenn er selbst abstürzt. So bleibt kein
    /// Prozess übrig.
    /// </summary>
    private static void StopWithTheToolbox(IHostApplicationLifetime lifetime)
    {
        var thread = new Thread(() =>
        {
            using var stdin = Console.OpenStandardInput();
            var buffer = new byte[256];
            while (stdin.Read(buffer) > 0)
            {
            }
            lifetime.StopApplication();
        })
        {
            IsBackground = true,
            Name = "End of standard input",
        };
        thread.Start();
    }
}
