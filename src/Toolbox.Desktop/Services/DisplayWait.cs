namespace Toolbox.Desktop.Services;

public static class DisplayWait
{
    /// <summary>
    /// Wartet auf einen eingeschalteten Bildschirm. Weiteren Starts sagt die App so lange ab, denn ausführen kann
    /// sie noch nichts.
    /// </summary>
    /// <param name="instance">null, wenn ohnehin niemand die App erreichen kann.</param>
    /// <param name="pause">Zwischen zwei Prüfungen, auf diesem Thread.</param>
    public static void UntilActive(SingleInstance? instance, Func<bool> isActive, Action pause)
    {
        if (isActive())
            return;
        using var stop = new CancellationTokenSource();
        var refusing = instance?.ListenAsync(received: null, _ => { }, stop.Token);
        while (!isActive())
            pause();
        stop.Cancel();
        // Erst danach ist die Pipe frei für die App selbst.
        refusing?.GetAwaiter().GetResult();
    }
}
