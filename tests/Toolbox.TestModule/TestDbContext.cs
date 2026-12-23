using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.TestModule;

public class Item
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DoneAt { get; set; }
}

public sealed class TestDbContext(DbContextOptions<TestDbContext> options)
    : ModuleDbContext(options, TestModule.FolderName)
{
    public DbSet<Item> Items => Set<Item>();

    protected override void BuildModel(ModelBuilder model) => model.Entity<Item>().ToTable("items");
}
