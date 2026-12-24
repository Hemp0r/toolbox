using System.Runtime.InteropServices;

namespace Toolbox.Desktop.Platform.Windows;

internal static class WindowsClipboard
{
    /// <returns>null, wenn Windows die Nummer nicht hergibt.</returns>
    public static long? Changes() => GetClipboardSequenceNumber() is > 0 and var number ? number : null;

    [DllImport("user32")]
    private static extern uint GetClipboardSequenceNumber();
}
