using System.Globalization;
using System.Runtime.CompilerServices;

namespace Toolbox.Tests;

/// <summary>
/// Alle Tests laufen auf Deutsch, gleich auf welchem Rechner. Wer Englisch prüft, sagt es: über "Accept-Language", die Sprache des
/// Browsers oder <see cref="CultureInfo.CurrentUICulture"/>.
/// </summary>
internal static class TestLanguage
{
    public const string Name = "de-DE";

#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Set()
    {
        var german = CultureInfo.GetCultureInfo(Name);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = german;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = german;
    }
}
