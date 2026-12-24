namespace Toolbox.Web;

/// <summary>Zeiten, wie man sie sagt: "vor 2 Min.", "gestern", "6 Tage".</summary>
public static class RelativeTime
{
    // Das Ende bestimmt die Uhr des Servers, "jetzt" die des Browsers. Ohne Spielraum wären sieben Tage
    // schon acht, wenn der Browser nur eine Sekunde nachgeht.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <param name="now">In der Zeitzone des Nutzers, denn "gestern" hängt davon ab.</param>
    public static string Ago(DateTimeOffset time, DateTimeOffset now) => (now - time) switch
    {
        { TotalMinutes: < 1 } => "gerade eben",
        { TotalHours: < 1 } age => $"vor {age.Minutes} Min.",
        { TotalDays: < 1 } age => $"vor {age.Hours} Std.",
        _ => (now.Date - time.ToOffset(now.Offset).Date).Days is > 1 and var days ? $"vor {days} Tagen" : "gestern",
    };

    /// <param name="days">Das Wort für mehrere Tage, je nach Satz "Tage" oder "Tagen".</param>
    /// <returns>Aufgerundet; null, wenn die Zeit schon vorbei ist.</returns>
    public static string? Left(DateTimeOffset end, DateTimeOffset now, string days)
    {
        var left = end - now;
        return (left - ClockTolerance) switch
        {
            _ when left <= TimeSpan.Zero => null,
            { TotalHours: <= 1 } => $"{Math.Ceiling(left.TotalMinutes)} Min.",
            { TotalDays: <= 1 } rounded => $"{Math.Ceiling(rounded.TotalHours)} Std.",
            var rounded => $"{Math.Ceiling(rounded.TotalDays)} {days}",
        };
    }
}
