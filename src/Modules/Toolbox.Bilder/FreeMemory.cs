using System.Runtime;
using System.Runtime.InteropServices;

namespace Toolbox.Bilder;

/// <summary>
/// Gibt freien Speicher an das System zurück. Von selbst behalten ihn .NET und die C-Bibliothek für später, und beim
/// Schreiben großer Bilder fehlte er dann im Container.
/// </summary>
internal static partial class FreeMemory
{
    public static void Release()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (!OperatingSystem.IsLinux())
            return;
        try
        {
            _ = MallocTrim(0);
        }
        catch (EntryPointNotFoundException)
        {
            // Gibt es nur in der glibc, nicht unter Alpine.
        }
    }

    [LibraryImport("libc", EntryPoint = "malloc_trim")]
    private static partial int MallocTrim(nuint pad);
}
