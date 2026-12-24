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
        var listening = instance.ListenAsync(command => received.Writer.TryWrite(command), ex => Assert.Fail(ex.ToString()), stop.Token);

        // Viele hintereinander: dabei trifft ein Start auch auf eine Verbindung, die gerade zugeht.
        foreach (var command in Enumerable.Repeat(Enum.GetValues<AppCommand>(), 20).SelectMany(all => all))
        {
            Assert.Equal(HandOver.Accepted, await SingleInstance.TrySendAsync(_directory.Path, command, Timeout));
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
        var listening = instance.ListenAsync(command => received.Writer.TryWrite(command), ex => Assert.Fail(ex.ToString()), stop.Token);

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

        Assert.Equal(HandOver.Accepted, await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, Timeout));
        Assert.Equal(AppCommand.Send, await received.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct));
        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Listener_recovers_when_the_pipe_cannot_be_created()
    {
        // Am Platz der Pipe liegt etwas anderes; unter Windows belegt eine zweite Pipe den Namen.
        var path = SingleInstance.PipeName(_directory.Path);
        IDisposable? other = null;
        if (OperatingSystem.IsWindows())
            other = new NamedPipeServerStream(path, PipeDirection.InOut, 1);
        else
            Directory.CreateDirectory(path);

        using var instance = SingleInstance.TryClaim(_directory.Path)!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var received = Channel.CreateUnbounded<AppCommand>();
        var failed = Channel.CreateUnbounded<Exception>();
        var listening = instance.ListenAsync(
            command => received.Writer.TryWrite(command), ex => failed.Writer.TryWrite(ex), stop.Token);
        await failed.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct);

        other?.Dispose();
        if (!OperatingSystem.IsWindows())
            Directory.Delete(path);
        Assert.Equal(HandOver.Accepted, await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, TimeSpan.FromSeconds(10)));
        Assert.Equal(AppCommand.Send, await received.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct));
        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Too_long_path_is_reported_and_nothing_crashes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unter Windows ist der Name immer kurz.");
        var folder = Path.Combine(_directory.Path, new string('x', 120));
        using var instance = SingleInstance.TryClaim(folder)!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var failed = new TaskCompletionSource<Exception>();
        var listening = instance.ListenAsync(_ => { }, ex => failed.TrySetResult(ex), stop.Token);
        await failed.Task.WaitAsync(Timeout, Ct);
        Assert.Equal(HandOver.NoAnswer, await SingleInstance.TrySendAsync(folder, AppCommand.Send, TimeSpan.FromMilliseconds(200)));
        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public void Folder_that_cannot_be_used_is_not_taken_for_a_running_app()
    {
        var file = Path.Combine(_directory.Path, "datei");
        File.WriteAllText(file, "");
        Assert.ThrowsAny<IOException>(() => SingleInstance.TryClaim(Path.Combine(file, "Toolbox")));

        // Statt der Sperrdatei ein Ordner.
        Directory.CreateDirectory(Path.Combine(_directory.Path, "lock"));
        Assert.ThrowsAny<IOException>(() => SingleInstance.TryClaim(_directory.Path));
    }

    [Fact]
    public async Task Nobody_listens()
        => Assert.Equal(HandOver.NoAnswer, await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, TimeSpan.FromMilliseconds(200)));

    [Fact]
    public async Task Waiting_for_a_display_turns_commands_away_at_once_and_then_makes_room()
    {
        using var instance = SingleInstance.TryClaim(_directory.Path)!;
        var active = false;
        var pauses = 0;
        var wait = Task.Run(() => DisplayWait.UntilActive(instance, AppCommand.Send, () => Volatile.Read(ref active), () =>
        {
            Interlocked.Increment(ref pauses);
            Thread.Sleep(1);
        }), Ct);

        foreach (var command in Enum.GetValues<AppCommand>())
            Assert.Equal(HandOver.NoDisplay, await SingleInstance.TrySendAsync(_directory.Path, command, Timeout));
        Assert.False(wait.IsCompleted);
        Assert.NotEqual(0, pauses);
        Volatile.Write(ref active, true);
        // Was inzwischen in der Zwischenablage liegt, war mit „send“ nicht gemeint.
        Assert.Equal(AppCommand.Show, await wait.WaitAsync(Timeout, Ct));

        // Danach nimmt die App selbst an.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var received = Channel.CreateUnbounded<AppCommand>();
        var listening = instance.ListenAsync(command => received.Writer.TryWrite(command), ex => Assert.Fail(ex.ToString()), stop.Token);
        Assert.Equal(HandOver.Accepted, await SingleInstance.TrySendAsync(_directory.Path, AppCommand.Send, Timeout));
        Assert.Equal(AppCommand.Send, await received.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct));
        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public void Active_display_needs_no_wait()
        => Assert.Equal(AppCommand.Send, DisplayWait.UntilActive(null, AppCommand.Send, () => true, () => Assert.Fail("Gewartet.")));
}
