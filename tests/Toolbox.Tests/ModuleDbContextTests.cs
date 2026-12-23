using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Tests;

public sealed class ModuleDbContextTests
{
    [Fact]
    public void Prefix_is_applied_once_to_derived_owned_and_join_tables()
    {
        var options = new DbContextOptionsBuilder<ShapesContext>().UseSqlite("Data Source=unused.db").Options;
        using var context = new ShapesContext(options);

        var tables = context.Model.GetEntityTypes().Select(t => t.GetTableName()).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(["shapes_Notes", "shapes_Tags", "shapes_links"], tables);
    }

    private sealed class ShapesContext(DbContextOptions<ShapesContext> options) : ModuleDbContext(options, "shapes")
    {
        protected override void BuildModel(ModelBuilder model)
        {
            model.Entity<Note>(note =>
            {
                note.ToTable("Notes");
                note.OwnsOne(n => n.Author);
                note.HasMany(n => n.Tags).WithMany().UsingEntity(join => join.ToTable("links"));
            });
            model.Entity<Tag>().ToTable("Tags");
            model.Entity<PinnedNote>();
        }
    }

    private class Note
    {
        public int Id { get; set; }
        public Author? Author { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    private sealed class PinnedNote : Note;

    private sealed class Author
    {
        public string Name { get; set; } = "";
    }

    private sealed class Tag
    {
        public int Id { get; set; }
    }
}
