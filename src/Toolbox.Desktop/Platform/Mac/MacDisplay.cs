using System.Runtime.InteropServices;
using static Toolbox.Desktop.Platform.Mac.CoreFoundation;

namespace Toolbox.Desktop.Platform.Mac;

public static class MacDisplay
{
    private const string Library = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const int NothingToDo = 1;

    private static readonly ChangedCallback Changed = (_, _, _) => { };
    private static readonly Lazy<int> Listening = new(() => CGDisplayRegisterReconfigurationCallback(Changed, 0));

    /// <summary>Ob ein Bildschirm an ist. Ohne einen stürzt Avalonia beim Start ab (Issues 14927 und 18895).</summary>
    // Bei einem Fehler lieber starten als ewig warten.
    public static bool IsActive() => CGGetActiveDisplayList(0, 0, out var count) != 0 || count > 0;

    /// <summary>
    /// Wartet und nimmt dabei Nachrichten des Systems an: ob die Zahl der Bildschirme sich auch ohne sie ändert,
    /// ist nicht dokumentiert. Nur vom Haupt-Thread aus.
    /// </summary>
    public static void Pause(TimeSpan time)
    {
        _ = Listening.Value;
        if (CFRunLoopRunInMode(DefaultMode, time.TotalSeconds, false) == NothingToDo)
            Thread.Sleep(time);
    }

    private delegate void ChangedCallback(uint display, uint flags, IntPtr context);

    [DllImport(Library)]
    private static extern int CGGetActiveDisplayList(uint max, IntPtr displays, out uint count);
    [DllImport(Library)]
    private static extern int CGDisplayRegisterReconfigurationCallback(ChangedCallback callback, IntPtr context);
}
