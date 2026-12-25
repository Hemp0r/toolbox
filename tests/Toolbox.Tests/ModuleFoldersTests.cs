namespace Toolbox.Tests;

public sealed class ModuleFoldersTests
{
    [Theory]
    [InlineData("snippets", "Toolbox.Snippets")]
    [InlineData("bilder", "Toolbox.Bilder")]
    [InlineData("dateien", "Toolbox.Dateien")]
    public void Real_modules_are_found_by_id(string id, string project)
        => Assert.Equal(project, ModuleFolders.ProjectFor(id));

    [Theory]
    [InlineData("good")]
    [InlineData("testmodule")]
    public void Everything_else_is_the_test_module(string folder)
        => Assert.Equal("Toolbox.TestModule", ModuleFolders.ProjectFor(folder));
}
