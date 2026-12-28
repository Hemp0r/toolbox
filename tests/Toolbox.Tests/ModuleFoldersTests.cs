namespace Toolbox.Tests;

public sealed class ModuleFoldersTests
{
    [Theory]
    [InlineData("good")]
    [InlineData("testmodule")]
    public void Everything_else_is_the_test_module(string folder)
        => Assert.Equal("Toolbox.TestModule", ModuleFolders.ProjectFor(folder));
}
