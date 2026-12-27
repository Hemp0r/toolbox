using Toolbox.Host.Modules;

namespace Toolbox.Tests;

public sealed class HostMemoryTests : IDisposable
{
    private const long Total = 16_000_000L * 1024;

    private readonly string _root = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    public HostMemoryTests() => Write("proc/meminfo", "MemTotal:       16000000 kB\nMemFree:         1000000 kB\n");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Limit_of_the_container_counts()
    {
        Write("proc/self/cgroup", "0::/\n");
        Write("sys/fs/cgroup/memory.max", "805306368\n");
        Assert.Equal(805306368, HostMemory.Read(_root).Bytes);
        Assert.True(HostMemory.Read(_root).Scarce);
    }

    [Fact]
    public void Without_a_limit_the_host_counts()
    {
        Write("proc/self/cgroup", "0::/\n");
        Write("sys/fs/cgroup/memory.max", "max\n");
        Assert.Equal(Total, HostMemory.Read(_root).Bytes);
        Assert.False(HostMemory.Read(_root).Scarce);
    }

    [Fact]
    public void Limit_above_the_memory_of_the_host_does_not_help()
    {
        Write("proc/self/cgroup", "0::/\n");
        Write("sys/fs/cgroup/memory.max", "64000000000\n");
        Assert.Equal(Total, HostMemory.Read(_root).Bytes);
    }

    [Fact]
    public void Limit_of_a_group_above_counts()
    {
        Write("proc/self/cgroup", "0::/dienste/toolbox\n");
        Write("sys/fs/cgroup/dienste/toolbox/memory.max", "max\n");
        Write("sys/fs/cgroup/dienste/memory.max", "900000000\n");
        Assert.Equal(900000000, HostMemory.Read(_root).Bytes);
    }

    [Theory]
    [InlineData("805306368", 805306368)]
    [InlineData("9223372036854771712", Total)]
    public void Old_control_groups_work_too(string limit, long expected)
    {
        Write("proc/self/cgroup", "5:memory:/docker/abc\n");
        Write("sys/fs/cgroup/memory/memory.limit_in_bytes", limit + "\n");
        Assert.Equal(expected, HostMemory.Read(_root).Bytes);
    }

    [Fact]
    public void Whoever_cannot_see_a_limit_does_not_know()
    {
        Write("proc/self/cgroup", "0::/\n");
        Assert.Null(HostMemory.Read(_root).Bytes);
        Assert.True(HostMemory.Read(_root).Scarce);
        Assert.Null(HostMemory.Read(Path.Combine(_root, "fehlt")).Bytes);
    }

    private void Write(string file, string text)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
