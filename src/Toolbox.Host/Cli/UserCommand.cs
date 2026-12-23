using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Cli;

/// <summary>
/// "toolbox user list | disable &lt;name|id&gt; | enable &lt;name|id&gt;": sperrt Nutzer, auch während der Dienst läuft.
/// Migriert nicht und legt keine Datenbank an.
/// </summary>
public static class UserCommand
{
    private const string Usage = "Aufruf: toolbox user list | disable <name|id> | enable <name|id>";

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
            return args is [var command, var nameOrId]
                ? await SetDisabledAsync(db, nameOrId, command == "disable", output, error)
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
        CoreDbContext db, string nameOrId, bool disable, TextWriter output, TextWriter error)
    {
        // Beides zugleich suchen: ein Name, der wie eine fremde ID aussieht, darf nicht das falsche Konto treffen.
        Guid? id = Guid.TryParseExact(nameOrId, "D", out var parsed) ? parsed : null;
        var users = await db.Users.Where(u => u.Id == id || u.Name == nameOrId).OrderBy(u => u.Id).ToListAsync();
        if (users is [])
            return Fail(error, $"Kein Nutzer mit dem Namen oder der ID \"{nameOrId}\".");
        if (users is not [var user])
        {
            var hint = users.Any(u => u.Id == id)
                ? "Das ist eine ID und zugleich ein Name: den einen Nutzer über seinen Namen ansprechen, "
                    + "den anderen über seine ID."
                : "Bitte die ID verwenden.";
            return Fail(error, $"\"{nameOrId}\" passt auf mehrere Nutzer, nichts geändert. {hint}\n"
                + string.Join('\n', users.Select(Describe)));
        }

        // Sonst beendete "enable" die Sitzungen und Tokens eines Nutzers, der gar nicht gesperrt war.
        if (!disable && !user.Disabled)
        {
            await output.WriteLineAsync($"\"{user.Name}\" ist nicht gesperrt.");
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
            ? $"\"{user.Name}\" ist gesperrt. Sitzungen und Tokens sind ungültig."
            : $"\"{user.Name}\" ist entsperrt und kann sich neu anmelden.");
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
