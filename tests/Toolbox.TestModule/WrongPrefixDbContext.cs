using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Toolbox.Abstractions;

namespace Toolbox.TestModule;

/// <summary>Nennt im Konstruktor ein anderes Präfix als die ID des Moduls.</summary>
public sealed class WrongPrefixDbContext(DbContextOptions<WrongPrefixDbContext> options)
    : ModuleDbContext(options, "falsch")
{
    protected override void BuildModel(ModelBuilder model) => model.Entity<Item>().ToTable("items");
}

[DbContext(typeof(WrongPrefixDbContext))]
[Migration("20261223000000_WrongPrefix")]
public sealed class WrongPrefixMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("CREATE TABLE falsch_items (Id TEXT PRIMARY KEY)");
}
