using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

public sealed class ModuleOutputTests : ILogger
{
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _log = [];
    private readonly ModuleOutput _output;

    public ModuleOutputTests() => _output = new ModuleOutput("probe", this, _clock);

    [Fact]
    public async Task Lines_carry_the_module_id()
    {
        await _output.ReadAsync(new StringReader("eins\r\nzwei\n\ndrei"));
        Assert.Equal(["Modul probe: eins", "Modul probe: zwei", "Modul probe: drei"], _log);
        Assert.Equal(["eins", "zwei", "drei"], _output.Lines);
    }

    [Fact]
    public async Task Endless_line_is_cut()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        await _output.ReadAsync(new EndlessLine(50_000_000));
        // Liest synchron auf diesem Thread. Mitwachsen dürfte der Puffer nicht.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 200_000);
        Assert.Equal(2_000, Assert.Single(_output.Lines).Length);
    }

    [Fact]
    public async Task Flood_is_limited_per_minute()
    {
        await _output.ReadAsync(Numbers(250));
        Assert.Equal(100, _log.Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await _output.ReadAsync(new StringReader("weiter\n"));

        Assert.Equal(["Modul probe: 150 weitere Zeilen ausgelassen", "Modul probe: weiter"], _log[100..]);
    }

    [Fact]
    public async Task Keeps_the_last_fifty_lines()
    {
        await _output.ReadAsync(Numbers(250));
        Assert.Equal(Enumerable.Range(200, 50).Select(i => $"{i}"), _output.Lines);
    }

    [Fact]
    public async Task Control_characters_do_not_reach_the_log()
    {
        await _output.ReadAsync(new StringReader("rot \u001b[31m\tda\n"));
        Assert.Equal(["rot ?[31m\tda"], _output.Lines);
    }

    private static StringReader Numbers(int count) => new(string.Concat(Enumerable.Range(0, count).Select(i => $"{i}\n")));

    private sealed class EndlessLine(int length) : TextReader
    {
        private int _left = length;

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            var count = Math.Min(_left, buffer.Length);
            buffer.Span[..count].Fill('x');
            _left -= count;
            return ValueTask.FromResult(count);
        }
    }

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => _log.Add(formatter(state, exception));
}
