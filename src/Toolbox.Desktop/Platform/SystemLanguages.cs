using System.Globalization;
using System.Runtime.InteropServices;
using Toolbox.Desktop.Platform.Mac;

namespace Toolbox.Desktop.Platform;

/// <summary>
/// Welche Sprachen der Nutzer in seinem System eingestellt hat. .NET kennt nur die erste, und am Mac ist das die Sprache für Zahlen und
/// Daten.
/// </summary>
public static class SystemLanguages
{
    /// <summary>Stellt die App um. Vor dem ersten Text aufrufen.</summary>
    public static void Use()
    {
        var chosen = Languages.Choose(Preferred());
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = chosen;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = chosen;
    }

    /// <returns>Das Liebste zuerst, zum Beispiel "de-DE" und "en".</returns>
    public static IReadOnlyList<string> Preferred()
    {
        var found = OperatingSystem.IsMacOS() ? CoreFoundation.PreferredLanguages()
            : OperatingSystem.IsWindows() ? OnWindows()
            : OnLinux(Environment.GetEnvironmentVariable);
        return found.Count > 0 ? found : [CultureInfo.CurrentUICulture.Name];
    }

    /// <summary>
    /// Wie bei gettext: Die erste gesetzte Variable gilt, und LANGUAGE darf mehrere nennen. Das zählt aber nur, wenn überhaupt eine
    /// Sprache eingestellt ist.
    /// </summary>
    public static IReadOnlyList<string> OnLinux(Func<string, string?> variable)
    {
        var locale = new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(variable).FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (locale is null || Tag(locale) is "C" or "POSIX")
            return [];
        return [.. (variable("LANGUAGE") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Append(locale).Select(Tag)];

        // Aus "de_DE.UTF-8" oder "de_DE@euro" wird "de-DE".
        static string Tag(string value) => value.Split('.', '@')[0].Replace('_', '-');
    }

    private static string[] OnWindows()
    {
        const uint names = 0x8;
        uint length = 0;
        if (!GetUserPreferredUILanguages(names, out _, null, ref length))
            return [];
        var buffer = new char[length];
        return GetUserPreferredUILanguages(names, out _, buffer, ref length)
            ? new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : [];
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserPreferredUILanguages(
        uint flags, out uint count, [Out, MarshalAs(UnmanagedType.LPArray)] char[]? languages, ref uint length);
}
