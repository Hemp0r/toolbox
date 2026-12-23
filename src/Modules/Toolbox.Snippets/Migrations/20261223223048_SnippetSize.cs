using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolbox.Snippets.Migrations;

/// <inheritdoc />
public partial class _20261223223048_SnippetSize : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "Size",
            table: "snippets_snippets",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);

        // Als BLOB zählt length Bytes statt Zeichen, auch hinter einem Nullzeichen.
        migrationBuilder.Sql("UPDATE snippets_snippets SET Size = length(CAST(Content AS BLOB))");

        migrationBuilder.CreateIndex(
            name: "IX_snippets_snippets_UserId_ExpiresAt_Size",
            table: "snippets_snippets",
            columns: new[] { "UserId", "ExpiresAt", "Size" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_snippets_snippets_UserId_ExpiresAt_Size",
            table: "snippets_snippets");

        migrationBuilder.DropColumn(
            name: "Size",
            table: "snippets_snippets");
    }
}
