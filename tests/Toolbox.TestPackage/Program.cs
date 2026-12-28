using Microsoft.Data.Sqlite;
using Toolbox.Abstractions;
using Toolbox.Module;

namespace Toolbox.TestPackage;

// Mit Namensraum, sonst gäbe es in den Tests zwei Klassen namens "Program".
internal static class PackageProgram
{
    // Dasselbe Paket läuft in Tests unter mehreren IDs, sie steht dann nur in module.json.
    private static async Task<int> Main(string[] args)
    {
        // Dann ist es das Programm für eine schwere Aufgabe, siehe HeavyTasks.
        if (args.Length > 0)
            return HeavyTasks.Run(args);
        var mode = Environment.GetEnvironmentVariable(ModuleProtocol.ModeVariable);
        if (mode == ModuleProtocol.ModeMigrate)
            await DamageAsync(Environment.GetEnvironmentVariable(ModuleProtocol.DataVariable)!);
        return await ModuleProgram.RunAsync(new ProbeModule(mode is null ? "probe" : ModuleSettings.Read().Id));
    }

    /// <summary>
    /// Liegt "langsam" im Datenordner, sind erst alle Notizen weg, und dann ist Zeit, den Strom abzustellen: Wer danach
    /// nicht die Sicherung zurückholt, hat sie verloren. Siehe .github/module-testen.py.
    /// </summary>
    private static async Task DamageAsync(string data)
    {
        if (!File.Exists(Path.Combine(data, "langsam")))
            return;
        await using (var db = new SqliteConnection($"Data Source={Path.Combine(data, "module.db")};Pooling=False"))
        {
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText = "DELETE FROM probe_notes";
            await command.ExecuteNonQueryAsync();
        }
        await File.WriteAllTextAsync(Path.Combine(data, "beschaedigt"), "");
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
}
