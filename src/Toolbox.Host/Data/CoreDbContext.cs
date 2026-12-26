using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Host.Data;

public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiToken> Tokens => Set<ApiToken>();
    public DbSet<ModuleSetting> Modules => Set<ModuleSetting>();
    public DbSet<ModuleGrant> Grants => Set<ModuleGrant>();
    public DbSet<ModuleRoleGrant> Roles => Set<ModuleRoleGrant>();
    public DbSet<CompletedSetup> Setup => Set<CompletedSetup>();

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
        modelBuilder.Entity<ModuleSetting>(module =>
        {
            module.ToTable("core_modules");
            module.HasKey(m => m.ModuleId);
        });
        modelBuilder.Entity<ModuleGrant>(grant =>
        {
            grant.ToTable("core_module_grants");
            grant.HasKey(g => new { g.ModuleId, g.Kind, g.Subject });
            grant.Property(g => g.Kind).HasConversion<string>();
        });
        modelBuilder.Entity<ModuleRoleGrant>(grant =>
        {
            grant.ToTable("core_module_roles");
            grant.HasKey(g => new { g.ModuleId, g.Role, g.Kind, g.Subject });
            grant.Property(g => g.Kind).HasConversion<string>();
        });
        modelBuilder.Entity<CompletedSetup>(setup =>
        {
            setup.ToTable("core_setup");
            setup.Property(s => s.Id).ValueGeneratedNever();
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
}
