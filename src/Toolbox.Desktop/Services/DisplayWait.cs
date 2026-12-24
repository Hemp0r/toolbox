namespace Toolbox.Desktop.Services;

public static class DisplayWait
{
    /// <summary>
    /// Wartet auf einen eingeschalteten Bildschirm. Weiteren Starts sagt die App so lange ab, denn ausführen kann
    /// sie noch nichts.
    /// </summary>
    /// <param name="instance">null, wenn ohnehin niemand die App erreichen kann.</param>
    /// <param name="command">Der Auftrag dieses Starts.</param>
    /// <param name="pause">Zwischen zwei Prüfungen, auf diesem Thread.</param>
    /// <returns>
    /// Was danach zu tun ist. Nach dem Warten nur noch starten: in der Zwischenablage liegt dann womöglich etwas anderes
    /// als beim Aufruf.
    /// </returns>
    public static AppCommand UntilActive(SingleInstance? instance, AppCommand command, Func<bool> isActive, Action pause)
    {
        if (isActive())
            return command;
        using var stop = new CancellationTokenSource();
        var refusing = instance?.ListenAsync(received: null, _ => { }, stop.Token);
        while (!isActive())
            pause();
        stop.Cancel();
        // Erst danach ist die Pipe frei für die App selbst.
        refusing?.GetAwaiter().GetResult();
        return AppCommand.Show;
    }
}
