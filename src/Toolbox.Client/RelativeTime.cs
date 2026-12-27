namespace Toolbox.Client;

/// <summary>Zeiten, wie man sie sagt: "vor 2 Min.", "gestern", "6 Tage".</summary>
public static class RelativeTime
{
    // Das Ende bestimmt die Uhr des Servers, "jetzt" die des Browsers. Ohne Spielraum wären sieben Tage
    // schon acht, wenn der Browser nur eine Sekunde nachgeht.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <param name="now">In der Zeitzone des Nutzers, denn "gestern" hängt davon ab.</param>
    public static string Ago(DateTimeOffset time, DateTimeOffset now) => (now - time) switch
    {
        { TotalMinutes: < 1 } => T($"just now"),
        { TotalHours: < 1 } age => T($"{age.Minutes} min ago"),
        { TotalDays: < 1 } age => T($"{age.Hours} h ago"),
        _ => (now.Date - time.ToOffset(now.Offset).Date).Days is > 1 and var days ? T($"{days} days ago") : T($"yesterday"),
    };

    /// <summary>"6 Tage", für "noch 6 Tage".</summary>
    /// <returns>Aufgerundet; null, wenn die Zeit schon vorbei ist.</returns>
    public static string? Left(DateTimeOffset end, DateTimeOffset now) => Count(end - now) switch
    {
        null => null,
        (var minutes, Unit.Minutes) => T($"{minutes} min"),
        (var hours, Unit.Hours) => T($"{hours} h"),
        (var days, _) => T($"{days} days"),
    };

    /// <summary>"in 6 Tagen", sonst wie <see cref="Left"/>.</summary>
    public static string? Until(DateTimeOffset end, DateTimeOffset now) => Count(end - now) switch
    {
        null => null,
        (var minutes, Unit.Minutes) => T($"in {minutes} min"),
        (var hours, Unit.Hours) => T($"in {hours} h"),
        (var days, _) => T($"in {days} days"),
    };

    private static (int Number, Unit Unit)? Count(TimeSpan left) => (left - ClockTolerance) switch
    {
        _ when left <= TimeSpan.Zero => null,
        { TotalHours: <= 1 } => ((int)Math.Ceiling(left.TotalMinutes), Unit.Minutes),
        { TotalDays: <= 1 } rounded => ((int)Math.Ceiling(rounded.TotalHours), Unit.Hours),
        var rounded => ((int)Math.Ceiling(rounded.TotalDays), Unit.Days),
    };

    private enum Unit
    {
        Minutes,
        Hours,
        Days,
    }
}
