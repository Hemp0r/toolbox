using System.IO.Pipes;
using System.Threading.Channels;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

public sealed class SingleInstanceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly TempDirectory _directory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Arguments()
    {
        Assert.Equal(AppCommand.Show, SingleInstance.ParseArguments([]));
        Assert.Equal(AppCommand.Send, SingleInstance.ParseArguments(["send"]));
        Assert.Equal(AppCommand.Latest, SingleInstance.ParseArguments(["latest"]));
        Assert.Null(SingleInstance.ParseArguments(["Send"]));
        Assert.Null(SingleInstance.ParseArguments(["1"]));
        Assert.Null(SingleInstance.ParseArguments(["send", "text"]));
    }

    [Fact]
    public void Only_one_at_a_time()
    {
        var folder = Path.Combine(_directory.Path, "neu");
        using (var first = SingleInstance.TryClaim(folder))
        {
            Assert.NotNull(first);
            Assert.Null(SingleInstance.TryClaim(folder));
        }
        using var next = SingleInstance.TryClaim(folder);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task Later_starts_hand_over_their_command()
    {
        using var instance = SingleInstance.TryClaim(_directory.Path)!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var received = Channel.CreateUnbounded<AppCommand>();
        var listening = instance.ListenAsync(command => received.Writer.TryWrite(command), stop.Token);

        // Viele hintereinander: dabei trifft ein Start auch auf eine Verbindung, die gerade zugeht.
        foreach (var command in Enumerable.Repeat(Enum.GetValues<AppCommand>(), 20).SelectMany(all => all))
        {
            Assert.True(await SingleInstance.TrySendAsync(_directory.Path, command, Timeout));
            Assert.Equal(command, await received.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct));
        }

        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Nonsense_does_not_stop_the_listener()
    {
        using var instance = SingleInstance.TryClaim(_directory.Path)!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var received = Channel.CreateUnbounded<AppCommand>();
        var listening = instance.ListenAsync(command => received.Writer.TryWrite(command), stop.Token);

        foreach (var garbage in new[] { "", "delete\n", new string('x', 100_000) })
        {
            await using var pipe = new NamedPipeClientStream(
                ".", SingleInstance.PipeName(_directory.Path), PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(Timeout, Ct);
            try
            {
                await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(garbage), Ct);
            }
            catch (IOException)
            {
                // Die App hört nach wenigen Zeichen auf zu lesen.
            }
        }

        Assert.True(await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, Timeout));
        Assert.Equal(AppCommand.Send, await received.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct));
        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Nobody_listens()
        => Assert.False(await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, TimeSpan.FromMilliseconds(200)));
}
