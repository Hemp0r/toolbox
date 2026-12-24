using System.Runtime.InteropServices;
using Avalonia.Input;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>
/// Tastenkürzel über Carbon; der einzige Weg, der keine Erlaubnis unter „Bedienungshilfen“ braucht. Nur vom
/// UI-Thread aus.
/// </summary>
/// <param name="codeOf">Die Nummer der Taste.</param>
public sealed class MacHotkeys(Func<Key, ushort> codeOf) : IHotkeys
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint Signature = 0x54425831; // "TBX1"
    private const int AlreadyExists = -9878;

    // Ohne Exclusive meldet macOS nie, dass eine Kombination vergeben ist, und beide Apps reagierten darauf.
    private const uint Exclusive = 1;

    private readonly List<IntPtr> _registered = [];

    // Hält den Rückruf am Leben, solange macOS ihn kennt.
    private EventHandler? _callback;
    private IntPtr _handler;

    public bool Supported => true;
    public event Action<HotkeyAction>? Pressed;

    event Action<HotkeyAction> IHotkeys.Pressed { add => Pressed += value; remove => Pressed -= value; }

    public bool TryRegister(HotkeyAction action, Hotkey key, out string? error)
    {
        Listen();
        var status = RegisterEventHotKey(
            codeOf(key.Key), Modifiers(key.Modifiers), new HotKeyId(Signature, (uint)action),
            GetEventDispatcherTarget(), Exclusive, out var registered);
        if (status == 0)
            _registered.Add(registered);
        error = status switch
        {
            0 => null,
            AlreadyExists => "Eine andere App benutzt diese Kombination schon.",
            _ => $"macOS nimmt diese Kombination nicht an ({status}).",
        };
        return status == 0;
    }

    public void Clear()
    {
        foreach (var hotkey in _registered)
            UnregisterEventHotKey(hotkey);
        _registered.Clear();
    }

    public void Dispose()
    {
        Clear();
        if (_handler != 0)
            RemoveEventHandler(_handler);
        _handler = 0;
    }

    public static uint Modifiers(KeyModifiers modifiers)
        => (modifiers.HasFlag(KeyModifiers.Meta) ? 0x100u : 0)
            | (modifiers.HasFlag(KeyModifiers.Shift) ? 0x200u : 0)
            | (modifiers.HasFlag(KeyModifiers.Alt) ? 0x800u : 0)
            | (modifiers.HasFlag(KeyModifiers.Control) ? 0x1000u : 0);

    private void Listen()
    {
        if (_handler != 0)
            return;
        _callback = OnEvent;
        var pressed = new EventType(0x6B657962, 5); // 'keyb', kEventHotKeyPressed
        InstallEventHandler(GetEventDispatcherTarget(), _callback, 1, in pressed, 0, out _handler);
    }

    private int OnEvent(IntPtr call, IntPtr e, IntPtr data)
    {
        const uint directObject = 0x2D2D2D2D, typeHotKeyId = 0x686B6964; // '----', 'hkid'
        const int notHandled = -9874;
        if (GetEventParameter(e, directObject, typeHotKeyId, 0, Marshal.SizeOf<HotKeyId>(), 0, out var id) != 0
            || id.Signature != Signature)
            return notHandled;
        Pressed?.Invoke((HotkeyAction)id.Id);
        return 0;
    }

    private delegate int EventHandler(IntPtr call, IntPtr e, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct HotKeyId(uint Signature, uint Id);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct EventType(uint Class, uint Kind);

    [DllImport(Carbon)]
    private static extern IntPtr GetEventDispatcherTarget();
    [DllImport(Carbon)]
    private static extern int InstallEventHandler(
        IntPtr target, EventHandler handler, nuint count, in EventType types, IntPtr data, out IntPtr installed);
    [DllImport(Carbon)]
    private static extern int RemoveEventHandler(IntPtr handler);
    [DllImport(Carbon)]
    private static extern int RegisterEventHotKey(
        uint code, uint modifiers, HotKeyId id, IntPtr target, uint options, out IntPtr registered);
    [DllImport(Carbon)]
    private static extern int UnregisterEventHotKey(IntPtr registered);
    [DllImport(Carbon)]
    private static extern int GetEventParameter(
        IntPtr e, uint name, uint type, IntPtr actualType, nint size, IntPtr actualSize, out HotKeyId value);
}
