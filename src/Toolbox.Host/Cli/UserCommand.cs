using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Cli;

/// <summary>
/// "toolbox user list | disable &lt;name&gt; | enable &lt;name&gt;": sperrt Nutzer, auch während der Dienst läuft.
/// Migriert nicht und legt keine Datenbank an.
/// </summary>
public static class UserCommand
{
    private const string Usage = "Aufruf: toolbox user list | disable <name> | enable <name>";

    /// <param name="args">Alles nach "user".</param>
    /// <returns>0 bei Erfolg, 1 bei Fehler.</returns>
    public static async Task<int> RunAsync(string[] args, IConfiguration config, TextWriter output, TextWriter error)
    {
        if (args is not (["list"] or ["disable" or "enable", _]))
            return Fail(error, Usage);

        var data = new DataDirectory(config["Data:Directory"] ?? "/data");
        if (!File.Exists(data.DatabaseFile))
            return Fail(error, $"Keine Datenbank gefunden: {data.DatabaseFile}");

        var options = new DbContextOptionsBuilder<CoreDbContext>();
        CoreDbContext.Configure(options, new SqliteConnectionStringBuilder
        {
            DataSource = data.DatabaseFile,
            Mode = SqliteOpenMode.ReadWrite,
        }.ToString());

        try
        {
            await using var db = new CoreDbContext(options.Options);
            return args is [var command, var name]
                ? await SetDisabledAsync(db, name, command == "disable", output, error)
                : await ListAsync(db, output);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return Fail(error, $"Datenbankfehler bei {data.DatabaseFile}: {ex.GetBaseException().Message}");
        }
    }

    private static async Task<int> ListAsync(CoreDbContext db, TextWriter output)
    {
        foreach (var user in await db.Users.OrderBy(u => u.Name).ToListAsync())
            await output.WriteLineAsync(Describe(user));
        return 0;
    }

    private static async Task<int> SetDisabledAsync(
        CoreDbContext db, string name, bool disable, TextWriter output, TextWriter error)
    {
        var users = await db.Users.Where(u => u.Name == name).ToListAsync();
        if (users is [])
            return Fail(error, $"Kein Nutzer mit dem Namen \"{name}\".");
        if (users is not [var user])
            return Fail(error, $"Mehrere Nutzer heißen \"{name}\", nichts geändert:\n"
                + string.Join('\n', users.Select(u => $"{Describe(u)}  {u.Issuer} {u.Subject}")));

        // Sonst beendete "enable" die Sitzungen und Tokens eines Nutzers, der gar nicht gesperrt war.
        if (!disable && !user.Disabled)
        {
            await output.WriteLineAsync($"\"{name}\" ist nicht gesperrt.");
            return 0;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        user.Disabled = disable;
        user.SessionStamp = Guid.NewGuid();
        await db.SaveChangesAsync();
        // Auch beim Entsperren: während des Sperrens kann noch ein Token entstanden sein.
        await db.Tokens.Where(t => t.UserId == user.Id).ExecuteDeleteAsync();
        await transaction.CommitAsync();

        await output.WriteLineAsync(disable
            ? $"\"{name}\" ist gesperrt. Sitzungen und Tokens sind ungültig."
            : $"\"{name}\" ist entsperrt und kann sich neu anmelden.");
        return 0;
    }

    private static string Describe(User user)
        => $"{user.Name}  {(user.Disabled ? "gesperrt" : "aktiv")}  seit {user.CreatedAt:yyyy-MM-dd}  {user.Id}";

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        return 1;
    }
}
