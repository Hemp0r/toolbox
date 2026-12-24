using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform.Windows;

/// <summary>
/// Windows meldet ein Tastenkürzel dem Thread, der es angemeldet hat. Dafür gibt es hier einen eigenen, der nur
/// auf Nachrichten wartet.
/// </summary>
public sealed class WindowsHotkeys : IHotkeys
{
    private const uint QuitMessage = 0x0012, HotkeyMessage = 0x0312, WorkMessage = 0x8000;
    private const int AlreadyRegistered = 1409;
    private const int UnknownError = -1;

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Lazy<uint> _thread;

    public WindowsHotkeys() => _thread = new Lazy<uint>(StartThread);

    public bool Supported => true;
    public event Action<HotkeyAction>? Pressed;

    event Action<HotkeyAction> IHotkeys.Pressed { add => Pressed += value; remove => Pressed -= value; }

    public bool TryRegister(HotkeyAction action, Hotkey key, out string? error)
    {
        var (modifiers, code) = Convert(key);
        var failure = Run(() => RegisterHotKey(0, (int)action, modifiers, code) ? 0 : Marshal.GetLastPInvokeError());
        error = failure switch
        {
            0 => null,
            AlreadyRegistered => "Eine andere App benutzt diese Kombination schon.",
            _ => $"Windows nimmt diese Kombination nicht an ({failure}).",
        };
        return failure == 0;
    }

    public void Clear()
    {
        if (!_thread.IsValueCreated)
            return;
        Run(() =>
        {
            foreach (var action in Enum.GetValues<HotkeyAction>())
                UnregisterHotKey(0, (int)action);
            return 0;
        });
    }

    public void Dispose()
    {
        // Mit dem Thread verschwinden auch seine Tastenkürzel.
        if (_thread.IsValueCreated)
            PostThreadMessage(_thread.Value, QuitMessage, 0, 0);
    }

    public static (uint Modifiers, uint Code) Convert(Hotkey key)
    {
        const uint noRepeat = 0x4000;
        var modifiers = noRepeat
            | (key.Modifiers.HasFlag(KeyModifiers.Alt) ? 1u : 0)
            | (key.Modifiers.HasFlag(KeyModifiers.Control) ? 2u : 0)
            | (key.Modifiers.HasFlag(KeyModifiers.Shift) ? 4u : 0)
            | (key.Modifiers.HasFlag(KeyModifiers.Meta) ? 8u : 0);
        var code = key.Key switch
        {
            >= Key.D0 and <= Key.D9 => '0' + (key.Key - Key.D0),
            >= Key.F1 and <= Key.F12 => 0x70 + (key.Key - Key.F1),
            _ => 'A' + (key.Key - Key.A),
        };
        return (modifiers, (uint)code);
    }

    /// <returns>Der Fehler von Windows; 0, wenn es geklappt hat.</returns>
    private int Run(Func<int> work)
    {
        var result = new TaskCompletionSource<int>();
        var thread = _thread.Value;
        _work.Enqueue(() =>
        {
            if (!result.Task.IsCompleted)
                result.TrySetResult(work());
        });
        if (!PostThreadMessage(thread, WorkMessage, 0, 0))
            // Der Thread erfährt nichts davon, also nicht warten. Holt er den Auftrag später doch, ist er hinfällig.
            result.TrySetResult(Marshal.GetLastPInvokeError() is var error and not 0 ? error : UnknownError);
        return result.Task.GetAwaiter().GetResult();
    }

    private uint StartThread()
    {
        var started = new TaskCompletionSource<uint>();
        new Thread(() =>
        {
            // Erst damit bekommt der Thread eine Warteschlange, in die andere etwas legen können.
            PeekMessage(out _, 0, 0, 0, 0);
            started.SetResult(GetCurrentThreadId());
            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Id == HotkeyMessage)
                    Pressed?.Invoke((HotkeyAction)(int)message.First);
                else if (message.Id == WorkMessage)
                    while (_work.TryDequeue(out var work))
                        work();
            }
        })
        { IsBackground = true, Name = "Tastenkürzel" }.Start();
        return started.Task.GetAwaiter().GetResult();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public nint First;
        public nint Second;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint code);
    [DllImport("user32")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);
    [DllImport("user32", EntryPoint = "PeekMessageW")]
    private static extern bool PeekMessage(out Message message, IntPtr window, uint first, uint last, uint remove);
    [DllImport("user32", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    private static extern bool PostThreadMessage(uint thread, uint message, nint first, nint second);
    [DllImport("kernel32")]
    private static extern uint GetCurrentThreadId();
}
