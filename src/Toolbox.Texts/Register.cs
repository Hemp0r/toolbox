#if TOOLBOX_TEXTS
using System.Runtime.CompilerServices;

namespace Toolbox.Texts;

// Übersetzt jedes Projekt mit einer de.json selbst mit, siehe Directory.Build.targets. Läuft, bevor es irgendetwas anderes tut.
internal static class Register
{
#pragma warning disable CA2255 // Gedacht für Anwendungen, und genau dort soll niemand daran denken müssen.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Run() => Translations.Add(typeof(Register).Assembly);
}
#endif
