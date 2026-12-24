using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolbox.Host.Data.Migrations;

/// <inheritdoc />
public partial class _20261224152839_AgentTokens : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Access",
            table: "core_tokens",
            type: "TEXT",
            nullable: false,
            defaultValue: "Api");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Access",
            table: "core_tokens");
    }
}
