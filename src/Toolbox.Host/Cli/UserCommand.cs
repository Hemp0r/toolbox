using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;

namespace Toolbox.Host.Cli;

/// <summary>
/// "toolbox user list | disable | enable | admin | unadmin &lt;name|id&gt;": sperrt Nutzer und ernennt Admins,
/// auch während der Dienst läuft.
/// Migriert nicht und legt keine Datenbank an.
/// </summary>
public static class UserCommand
{
    private const string Usage = "Usage: toolbox user list | disable <name|id> | enable <name|id> | admin <name|id> | unadmin <name|id>";

    /// <param name="args">Alles nach "user".</param>
    /// <returns>0 bei Erfolg, 1 bei Fehler.</returns>
    public static async Task<int> RunAsync(string[] args, IConfiguration config, TextWriter output, TextWriter error)
    {
        if (args is not (["list"] or ["disable" or "enable" or "admin" or "unadmin", _]))
            return Fail(error, Usage);

        var data = new DataDirectory(config["Data:Directory"] ?? "/data");
        if (!File.Exists(data.DatabaseFile))
            return Fail(error, $"No database found: {data.DatabaseFile}");

        var options = new DbContextOptionsBuilder<CoreDbContext>();
        CoreDbContext.Configure(options, new SqliteConnectionStringBuilder
        {
            DataSource = data.DatabaseFile,
            Mode = SqliteOpenMode.ReadWrite,
        }.ToString());

        try
        {
            await using var db = new CoreDbContext(options.Options);
            if (args is not [var command, var nameOrId])
                return await ListAsync(db, output);
            if (await FindAsync(db, nameOrId, error) is not { } user)
                return 1;
            return command is "admin" or "unadmin"
                ? await SetAdminAsync(db, user, command == "admin", output)
                : await SetDisabledAsync(db, user, command == "disable", output);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return Fail(error, $"Database error at {data.DatabaseFile}: {ex.GetBaseException().Message}");
        }
    }

    private static async Task<int> ListAsync(CoreDbContext db, TextWriter output)
    {
        foreach (var user in await db.Users.OrderBy(u => u.Name).ToListAsync())
            await output.WriteLineAsync(Describe(user));
        return 0;
    }

    /// <returns>null, wenn nicht genau ein Nutzer passt; die Meldung ist dann schon geschrieben.</returns>
    private static async Task<User?> FindAsync(CoreDbContext db, string nameOrId, TextWriter error)
    {
        // Beides zugleich suchen: ein Name, der wie eine fremde ID aussieht, darf nicht das falsche Konto treffen.
        Guid? id = Guid.TryParseExact(nameOrId, "D", out var parsed) ? parsed : null;
        var users = await db.Users.Where(u => u.Id == id || u.Name == nameOrId).OrderBy(u => u.Id).ToListAsync();
        if (users is [var user])
            return user;

        if (users is [])
        {
            Fail(error, $"No user with the name or ID \"{nameOrId}\".");
            return null;
        }

        var hint = users.Any(u => u.Id == id)
            ? "This is an ID and also a name: address one user by name and the other by ID."
            : "Please use the ID.";
        Fail(error, $"\"{nameOrId}\" matches several users, nothing changed. {hint}\n"
            + string.Join('\n', users.Select(Describe)));
        return null;
    }

    private static async Task<int> SetAdminAsync(CoreDbContext db, User user, bool admin, TextWriter output)
    {
        user.IsAdmin = admin;
        await db.SaveChangesAsync();
        await output.WriteLineAsync((admin, user.Disabled) switch
        {
            (true, false) => $"\"{user.Name}\" is an admin.",
            (true, true) => $"\"{user.Name}\" is an admin, but blocked. This only takes effect after \"toolbox user enable\".",
            _ => $"\"{user.Name}\" is no longer an appointed admin. Members of the group in \"Auth:AdminGroup\" still are.",
        });
        return 0;
    }

    private static async Task<int> SetDisabledAsync(CoreDbContext db, User user, bool disable, TextWriter output)
    {
        // Sonst beendete "enable" die Sitzungen und Tokens eines Nutzers, der gar nicht gesperrt war.
        if (!disable && !user.Disabled)
        {
            await output.WriteLineAsync($"\"{user.Name}\" is not blocked.");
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
            ? $"\"{user.Name}\" is blocked. Sessions and tokens are invalid."
            : $"\"{user.Name}\" is unblocked and can sign in again.");
        return 0;
    }

    private static string Describe(User user)
        => $"{user.Name}  {(user.Disabled ? "blocked" : "active")}  since {user.CreatedAt:yyyy-MM-dd}  {user.Id}"
            + (user.IsAdmin ? "  admin" : "");

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        return 1;
    }
}
