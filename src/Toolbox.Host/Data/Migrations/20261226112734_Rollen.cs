using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolbox.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261226112734_Rollen : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "core_module_roles",
            columns: table => new
            {
                ModuleId = table.Column<string>(type: "TEXT", nullable: false),
                Role = table.Column<string>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Subject = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_core_module_roles", x => new { x.ModuleId, x.Role, x.Kind, x.Subject });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "core_module_roles");
    }
}
