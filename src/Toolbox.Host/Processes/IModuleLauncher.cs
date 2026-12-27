using System.Collections.ObjectModel;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <param name="Mode"><c>serve</c> oder <c>migrate</c>.</param>
/// <param name="Secret">Gilt nur für diesen einen Start.</param>
public sealed record ModuleLaunch(InstalledModule Module, string Mode, string Secret)
{
    /// <summary>Alle Einstellungen aus module.json mit ihrem geltenden Wert.</summary>
    public IReadOnlyDictionary<string, long> Settings { get; init; } = ReadOnlyDictionary<string, long>.Empty;

    /// <summary>Unter welcher Adresse seine öffentlichen Wege erreichbar sind; null, wenn es keine gibt.</summary>
    public string? PublicUrl { get; init; }

    // Das Geheimnis soll nie in einem Log landen, auch nicht über ein ausgegebenes Objekt.
    public override string ToString() => $"{Module.Id} ({Mode})";
}

/// <summary>Startet einen Prozess. In Tests läuft das Modul stattdessen im Testprozess.</summary>
public interface IModuleLauncher
{
    IModuleProcess Start(ModuleLaunch launch, ModuleOutput output);
}

public interface IModuleProcess
{
    /// <summary>Der Rückgabewert, sobald der Prozess weg ist.</summary>
    Task<int> Exited { get; }

    /// <summary>Bittet um ein geordnetes Ende.</summary>
    void RequestStop();

    /// <summary>Beendet sofort, samt Kindprozessen.</summary>
    void Kill();
}
