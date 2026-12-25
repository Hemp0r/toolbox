using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolbox.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261225202628_AdminUndRechte : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Groups",
            table: "core_users",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<DateTime>(
            name: "GroupsReadAt",
            table: "core_users",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsAdmin",
            table: "core_users",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "core_module_grants",
            columns: table => new
            {
                ModuleId = table.Column<string>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Subject = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_core_module_grants", x => new { x.ModuleId, x.Kind, x.Subject });
            });

        migrationBuilder.CreateTable(
            name: "core_modules",
            columns: table => new
            {
                ModuleId = table.Column<string>(type: "TEXT", nullable: false),
                Disabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Restricted = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_core_modules", x => x.ModuleId);
            });

        migrationBuilder.CreateTable(
            name: "core_setup",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                CompletedBy = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_core_setup", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "core_module_grants");

        migrationBuilder.DropTable(
            name: "core_modules");

        migrationBuilder.DropTable(
            name: "core_setup");

        migrationBuilder.DropColumn(
            name: "Groups",
            table: "core_users");

        migrationBuilder.DropColumn(
            name: "GroupsReadAt",
            table: "core_users");

        migrationBuilder.DropColumn(
            name: "IsAdmin",
            table: "core_users");
    }
}
