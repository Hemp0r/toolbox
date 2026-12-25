using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Toolbox.Abstractions;

namespace Toolbox.TestPackage;

public class Note
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Text { get; set; }
    public DateTime CreatedAt { get; set; }
}

// Immer dasselbe Präfix, egal unter welcher ID: EF Core merkt sich das Modell je Typ für den ganzen Testprozess.
public sealed class NotesDbContext(DbContextOptions<NotesDbContext> options) : ModuleDbContext(options, "probe")
{
    public DbSet<Note> Notes => Set<Note>();

    protected override void BuildModel(ModelBuilder model) => model.Entity<Note>().ToTable("notes");
}

[DbContext(typeof(NotesDbContext))]
[Migration("20261225000000_Initial")]
public sealed class InitialMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CreateTable(
        name: "probe_notes",
        columns: table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            Text = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
        },
        constraints: table => table.PrimaryKey("PK_probe_notes", x => x.Id));
}

/// <summary>Hinterlässt eine Notiz mit den Namen aller Kopfzeilen des Kerns. Hängt, solange im Datenordner "hang" liegt.</summary>
public sealed class CleanupNote(
    NotesDbContext db, TimeProvider time, IHttpContextAccessor http, ToolboxDatabase database) : ICleanupTask
{
    public async Task RunAsync(CancellationToken ct)
    {
        var data = Path.GetDirectoryName(new SqliteConnectionStringBuilder(database.ConnectionString).DataSource)!;
        if (File.Exists(Path.Combine(data, "hang")))
            await Task.Delay(Timeout.Infinite, ct);
        var headers = http.HttpContext!.Request.Headers.Keys
            .Where(name => name.StartsWith(ModuleProtocol.HeaderPrefix) && name != ModuleProtocol.Secret);
        db.Notes.Add(new Note { Text = string.Join(' ', ["aufgeräumt", .. headers]), CreatedAt = time.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
    }
}
