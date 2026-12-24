using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Threading;
using static Toolbox.Desktop.Platform.Mac.ObjC;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>
/// Das Symbol in der Menüleiste. Avalonias eigenes kann am Mac nur ein Menü öffnen; hier öffnet ein Klick das
/// Fenster und ein Rechtsklick oder Ctrl-Klick das Menü.
/// </summary>
public sealed class MacTray : ITray
{
    private const double SquareLength = -2;
    private const double ImageSize = 18;
    private const nint LeftMouseDown = 1, RightMouseUp = 4, ControlKey = 1 << 18;

    // macOS kennt die Klasse nur einmal, und Rückrufe dürfen nicht eingesammelt werden.
    private static readonly ActionMethod Clicked = (_, _, _) => Current?.OnClick();
    private static readonly ActionMethod Chosen = (_, _, item) => Current?.OnChosen((int)Send(item, "tag"));
    private static readonly Lazy<IntPtr> TargetClass = new(CreateTargetClass);

    private static MacTray? Current;

    private readonly Action _clicked;
    private readonly IReadOnlyList<TrayEntry?> _entries;
    private readonly IntPtr _item;
    private readonly IntPtr _button;
    private readonly IntPtr _menu;

    private MacTray(Action clicked, IReadOnlyList<TrayEntry?> entries)
    {
        (_clicked, _entries) = (clicked, entries);
        var target = Send(TargetClass.Value, "new");
        _item = Send(Send(Send(Class("NSStatusBar"), "systemStatusBar"), "statusItemWithLength:", SquareLength), "retain");
        _button = Send(_item, "button");
        _menu = CreateMenu(target);

        using var name = new CFString("Toolbox");
        var image = CreateImage();
        Send(image, "setAccessibilityDescription:", name.Handle);
        Send(_button, "setImage:", image);
        Send(_button, "setToolTip:", name.Handle);
        Send(_button, "setTarget:", target);
        Send(_button, "setAction:", Selector("clicked:"));
        // Das Fenster öffnet sich wie jedes Menü der Leiste schon beim Drücken.
        Send(_button, "sendActionOn:", (1 << (int)LeftMouseDown) | (1 << (int)RightMouseUp));
    }

    /// <summary>Es gibt höchstens eines zugleich.</summary>
    public static ITray Show(Action clicked, IReadOnlyList<TrayEntry?> menu) => Current = new MacTray(clicked, menu);

    public PixelRect? Area
    {
        get
        {
            var window = Send(_button, "window");
            var screens = Send(Class("NSScreen"), "screens");
            if (window == 0 || Send(screens, "count") == 0)
                return null;
            // Avalonia zählt wie AppKit in Punkten, aber vom oberen Rand des Hauptbildschirms nach unten.
            var primary = Frame(Send(screens, "objectAtIndex:", 0));
            var icon = Frame(window);
            return new PixelRect(
                (int)icon.X, (int)(primary.Y + primary.Height - icon.Y - icon.Height), (int)icon.Width, (int)icon.Height);
        }
    }

    public void Dispose()
    {
        if (Current != this)
            return;
        Current = null;
        Send(Send(Class("NSStatusBar"), "systemStatusBar"), "removeStatusItem:", _item);
        Send(_item, "release");
        Send(_menu, "release");
    }

    private void OnClick()
    {
        var e = Send(Send(Class("NSApplication"), "sharedApplication"), "currentEvent");
        // Ohne Maus, etwa über VoiceOver, ist es ein gewöhnlicher Klick.
        var type = e == 0 ? 0 : Send(e, "type");
        if (type == RightMouseUp || type == LeftMouseDown && (Send(e, "modifierFlags") & ControlKey) != 0)
            OpenMenu();
        else
            // Nicht in diesem Aufruf: eine Ausnahme käme sonst in AppKit an.
            Dispatcher.UIThread.Post(_clicked);
    }

    private void OpenMenu()
    {
        // Mit einem Menü öffnet jeder Klick dieses Menü. Deshalb hat das Symbol es nur, solange es offen ist.
        Send(_item, "setMenu:", _menu);
        Send(_button, "performClick:", 0);
        Send(_item, "setMenu:", 0);
    }

    private void OnChosen(int index) => Dispatcher.UIThread.Post(_entries[index]!.Run);

    private IntPtr CreateMenu(IntPtr target)
    {
        var menu = Send(Class("NSMenu"), "new");
        using var noKey = new CFString("");
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i] is not { } entry)
            {
                Send(menu, "addItem:", Send(Class("NSMenuItem"), "separatorItem"));
                continue;
            }
            using var text = new CFString(entry.Text);
            var item = Send(
                Send(Class("NSMenuItem"), "alloc"), "initWithTitle:action:keyEquivalent:",
                text.Handle, Selector("chosen:"), noKey.Handle);
            Send(item, "setTarget:", target);
            Send(item, "setTag:", i);
            Send(menu, "addItem:", item);
            Send(item, "release");
        }
        return menu;
    }

    private static IntPtr CreateImage()
    {
        using var stream = AssetLoader.Open(new Uri("avares://toolbox-desktop/Assets/menubar.png"));
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var data = CoreFoundation.Data(bytes);
        var image = Send(Send(Class("NSImage"), "alloc"), "initWithData:", data);
        CoreFoundation.CFRelease(data);
        Send(image, "setSize:", new ObjC.Size(ImageSize, ImageSize));
        // Die Farbe bestimmt dann die Menüleiste, hell oder dunkel.
        Send(image, "setTemplate:", 1);
        return Send(image, "autorelease");
    }

    private static IntPtr CreateTargetClass()
    {
        var type = AllocateClass(Class("NSObject"), "ToolboxTrayTarget", 0);
        AddMethod(type, Selector("clicked:"), Clicked, "v@:@");
        AddMethod(type, Selector("chosen:"), Chosen, "v@:@");
        RegisterClass(type);
        return type;
    }
}
