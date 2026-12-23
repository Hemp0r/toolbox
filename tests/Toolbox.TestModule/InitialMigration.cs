using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Toolbox.TestModule;

// Von Hand und ohne Snapshot: der Tabellenname hängt vom Ordnernamen ab.
[DbContext(typeof(TestDbContext))]
[Migration("20261223000000_Initial")]
public sealed class InitialMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: TestModule.FolderName + "_items",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                DoneAt = table.Column<DateTime>(type: "TEXT", nullable: true),
            },
            constraints: table => table.PrimaryKey($"PK_{TestModule.FolderName}_items", x => x.Id));

        if (TestModule.FolderName == "badmigration")
            migrationBuilder.Sql("DAS IST KEIN SQL");
    }
}
