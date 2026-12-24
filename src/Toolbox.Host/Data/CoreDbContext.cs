using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Host.Data;

public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiToken> Tokens => Set<ApiToken>();

    public static void Configure(DbContextOptionsBuilder options, string connectionString)
        => options.UseSqlite(connectionString, sqlite => sqlite.MigrationsHistoryTable("core___EFMigrationsHistory"));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("core_users");
            user.HasIndex(u => new { u.Issuer, u.Subject }).IsUnique();
        });
        modelBuilder.Entity<ApiToken>(token =>
        {
            token.ToTable("core_tokens");
            token.HasIndex(t => t.Hash).IsUnique();
            token.Property(t => t.Access).HasConversion<string>();
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
}
