namespace Toolbox.Web.Tests;

public sealed class FileSizeTests
{
    [Theory]
    [InlineData(0, "0 Byte")]
    [InlineData(999, "999 Byte")]
    [InlineData(1500, "1,5 KB")]
    [InlineData(999_999, "1 MB")]
    [InlineData(999_999_999, "1 GB")]
    public void Sizes_are_readable(long bytes, string text) => Assert.Equal(text, FileSize.Text(bytes));
}
