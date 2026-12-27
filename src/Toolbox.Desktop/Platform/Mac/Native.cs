using System.Runtime.InteropServices;
using System.Text;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>Aufrufe in Objective-C. Nur vom UI-Thread aus, dort räumt AppKit nach jedem Ereignis auf.</summary>
internal static class ObjC
{
    private const string Library = "/usr/lib/libobjc.dylib";

    // Ohne AppKit gäbe es die Klassen nicht.
    private static readonly IntPtr AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");

    public static IntPtr Class(string name) => AppKit == 0 ? 0 : objc_getClass(name);

    [DllImport(Library)]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Library, EntryPoint = "sel_registerName")]
    public static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Library, EntryPoint = "objc_allocateClassPair")]
    public static extern IntPtr AllocateClass(IntPtr parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint extra);

    [DllImport(Library, EntryPoint = "class_addMethod")]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool AddMethod(
        IntPtr type, IntPtr selector, ActionMethod method, [MarshalAs(UnmanagedType.LPUTF8Str)] string signature);

    [DllImport(Library, EntryPoint = "objc_registerClassPair")]
    public static extern void RegisterClass(IntPtr type);

    /// <summary>Eine Methode ohne Rückgabewert mit dem Absender als Argument.</summary>
    public delegate void ActionMethod(IntPtr self, IntPtr selector, IntPtr sender);

    // Jede Signatur braucht ihre eigene Deklaration, sonst landen die Argumente am falschen Platz.
    public static IntPtr Send(IntPtr target, string selector) => Send0(target, Selector(selector));
    public static IntPtr Send(IntPtr target, string selector, nint argument) => Send1(target, Selector(selector), argument);
    public static IntPtr Send(IntPtr target, string selector, nint first, nint second)
        => Send2(target, Selector(selector), first, second);
    public static IntPtr Send(IntPtr target, string selector, nint first, nint second, nint third)
        => Send3(target, Selector(selector), first, second, third);
    public static IntPtr Send(IntPtr target, string selector, double argument)
        => SendDouble(target, Selector(selector), argument);
    public static IntPtr Send(IntPtr target, string selector, Size argument)
        => SendSize(target, Selector(selector), argument);

    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send0(IntPtr target, IntPtr selector);
    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send1(IntPtr target, IntPtr selector, nint a);
    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send2(IntPtr target, IntPtr selector, nint a, nint b);
    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send3(IntPtr target, IntPtr selector, nint a, nint b, nint c);
    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendDouble(IntPtr target, IntPtr selector, double a);
    [DllImport(Library, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendSize(IntPtr target, IntPtr selector, Size a);

    /// <summary>
    /// Der Rahmen eines Fensters oder Bildschirms. Als Objekt, weil Strukturen dieser Größe je nach Prozessor
    /// auf verschiedenen Wegen zurückkommen.
    /// </summary>
    public static Rect Frame(IntPtr target)
    {
        using var key = new CFString("frame");
        var value = Send(target, "valueForKey:", key.Handle);
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<Rect>());
        try
        {
            Send(value, "getValue:size:", buffer, Marshal.SizeOf<Rect>());
            return Marshal.PtrToStructure<Rect>(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Size(double Width, double Height);

    /// <summary>Wie in AppKit: vom linken unteren Rand des Hauptbildschirms aus, nach oben.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Rect(double X, double Y, double Width, double Height);
}

/// <summary>Ein Text für CoreFoundation und ebenso für Objective-C.</summary>
internal sealed class CFString(string text) : IDisposable
{
    public IntPtr Handle { get; } = CoreFoundation.CFStringCreateWithCharacters(0, text, text.Length);

    public void Dispose() => CoreFoundation.CFRelease(Handle);
}

internal static class CoreFoundation
{
    private const string Library = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;

    private static readonly IntPtr Handle = NativeLibrary.Load(Library);
    private static readonly IntPtr KeyCallbacks = NativeLibrary.GetExport(Handle, "kCFTypeDictionaryKeyCallBacks");
    private static readonly IntPtr ValueCallbacks = NativeLibrary.GetExport(Handle, "kCFTypeDictionaryValueCallBacks");

    public static readonly IntPtr DefaultMode = Constant(Handle, "kCFRunLoopDefaultMode");
    public static readonly IntPtr True = Constant(Handle, "kCFBooleanTrue");

    /// <summary>Der Wert einer Konstante; die Bibliothek gibt nur ihre Adresse her.</summary>
    public static IntPtr Constant(IntPtr library, string name)
        => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));

    /// <summary>Hält die Werte fest; der Aufrufer gibt das Verzeichnis mit <see cref="CFRelease"/> frei.</summary>
    public static IntPtr Dictionary(params ReadOnlySpan<(IntPtr Key, IntPtr Value)> entries)
    {
        var dictionary = CFDictionaryCreateMutable(0, 0, KeyCallbacks, ValueCallbacks);
        foreach (var (key, value) in entries)
            CFDictionarySetValue(dictionary, key, value);
        return dictionary;
    }

    public static IntPtr Data(byte[] bytes) => CFDataCreate(0, bytes, bytes.Length);

    public static byte[] Bytes(IntPtr data)
    {
        var bytes = new byte[CFDataGetLength(data)];
        Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
        return bytes;
    }

    public static string? Text(IntPtr text)
    {
        if (text == 0)
            return null;
        var buffer = new byte[1024];
        return CFStringGetCString(text, buffer, buffer.Length, Utf8)
            ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0))
            : null;
    }

    /// <summary>Die Kennung aus der Info.plist; null, wenn die App nicht als Paket läuft.</summary>
    public static string? BundleIdentifier()
    {
        var bundle = CFBundleGetMainBundle();
        return bundle == 0 ? null : Text(CFBundleGetIdentifier(bundle));
    }

    /// <summary>Die Liste aus den Systemeinstellungen. Eine eigene Sprache nur für diese App steht darin vorn.</summary>
    public static IReadOnlyList<string> PreferredLanguages()
    {
        var languages = CFLocaleCopyPreferredLanguages();
        if (languages == 0)
            return [];
        try
        {
            return [.. Enumerable.Range(0, (int)CFArrayGetCount(languages)).Select(i => Text(CFArrayGetValueAtIndex(languages, i))).OfType<string>()];
        }
        finally
        {
            CFRelease(languages);
        }
    }

    [DllImport(Library)]
    private static extern IntPtr CFLocaleCopyPreferredLanguages();
    [DllImport(Library)]
    public static extern int CFRunLoopRunInMode(
        IntPtr mode, double seconds, [MarshalAs(UnmanagedType.I1)] bool returnAfterSourceHandled);
    [DllImport(Library)]
    public static extern void CFRelease(IntPtr value);
    [DllImport(Library)]
    public static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(Library)]
    public static extern IntPtr CFStringCreateWithCharacters(
        IntPtr allocator, [MarshalAs(UnmanagedType.LPWStr)] string text, nint length);
    [DllImport(Library)]
    public static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(Library)]
    public static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(Library)]
    public static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(Library)]
    private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(Library)]
    private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
    [DllImport(Library)]
    private static extern IntPtr CFDictionaryCreateMutable(
        IntPtr allocator, nint capacity, IntPtr keyCallbacks, IntPtr valueCallbacks);
    [DllImport(Library)]
    private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
    [DllImport(Library)]
    private static extern IntPtr CFBundleGetMainBundle();
    [DllImport(Library)]
    private static extern IntPtr CFBundleGetIdentifier(IntPtr bundle);
    [DllImport(Library)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
}
