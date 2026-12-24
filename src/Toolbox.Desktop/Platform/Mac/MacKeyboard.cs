using System.Runtime.InteropServices;
using Avalonia.Input;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>
/// Welche Taste gemeint ist. macOS nummeriert sie nach ihrem Platz, die App nennt Buchstaben: das Z liegt auf
/// einer deutschen Tastatur woanders als auf einer amerikanischen.
/// </summary>
public static class MacKeyboard
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const ushort LastCode = 127;

    // Plätze auf der amerikanischen Tastatur, von A bis Z.
    private static readonly ushort[] Letters =
        [0, 11, 8, 2, 14, 3, 5, 4, 34, 38, 40, 37, 46, 45, 31, 35, 12, 15, 1, 17, 32, 9, 13, 7, 16, 6];
    private static readonly ushort[] Digits = [29, 18, 19, 20, 21, 23, 22, 26, 28, 25];
    private static readonly ushort[] FunctionKeys = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111];

    /// <param name="types">Was der Platz auf der benutzten Tastatur ohne Zusatztaste tippt.</param>
    public static ushort CodeOf(Key key, Func<ushort, char?> types)
    {
        if (key is >= Key.F1 and <= Key.F12)
            return FunctionKeys[key - Key.F1];
        // Auch Avalonia benennt die Zifferntasten nach ihrem Platz.
        if (key is >= Key.D0 and <= Key.D9)
            return Digits[key - Key.D0];

        var letter = (char)('a' + (key - Key.A));
        for (ushort code = 0; code <= LastCode; code++)
        {
            if (types(code) == letter)
                return code;
        }
        // Zum Beispiel eine kyrillische Tastatur.
        return Letters[key - Key.A];
    }

    /// <summary>Für die gerade eingestellte Tastatur. macOS erlaubt das nur auf dem UI-Thread.</summary>
    public static ushort CodeOf(Key key)
    {
        var source = TISCopyCurrentKeyboardLayoutInputSource();
        try
        {
            var data = source == 0 ? 0 : TISGetInputSourceProperty(
                source, CoreFoundation.Constant(NativeLibrary.Load(Carbon), "kTISPropertyUnicodeKeyLayoutData"));
            var layout = data == 0 ? 0 : CoreFoundation.CFDataGetBytePtr(data);
            return CodeOf(key, code => layout == 0 ? null : Typed(layout, code));
        }
        finally
        {
            if (source != 0)
                CoreFoundation.CFRelease(source);
        }
    }

    private static char? Typed(IntPtr layout, ushort code)
    {
        const ushort display = 3; // kUCKeyActionDisplay
        const uint noDeadKeys = 1;
        uint dead = 0;
        var text = new char[4];
        return UCKeyTranslate(
            layout, code, display, 0, LMGetKbdType(), noDeadKeys, ref dead, text.Length, out var length, text) == 0
            && length == 1 ? text[0] : null;
    }

    [DllImport(Carbon)]
    private static extern IntPtr TISCopyCurrentKeyboardLayoutInputSource();
    [DllImport(Carbon)]
    private static extern IntPtr TISGetInputSourceProperty(IntPtr source, IntPtr key);
    [DllImport(Carbon)]
    private static extern byte LMGetKbdType();
    [DllImport(Carbon, CharSet = CharSet.Unicode)]
    private static extern int UCKeyTranslate(
        IntPtr layout, ushort code, ushort action, uint modifiers, uint keyboardType, uint options, ref uint dead,
        nint capacity, out nint length, [Out] char[] text);
}
