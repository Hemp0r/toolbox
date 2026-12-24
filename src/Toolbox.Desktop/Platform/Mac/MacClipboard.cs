namespace Toolbox.Desktop.Platform.Mac;

internal static class MacClipboard
{
    public static long? Changes()
        => ObjC.Send(ObjC.Send(ObjC.Class("NSPasteboard"), "generalPasteboard"), "changeCount");
}
