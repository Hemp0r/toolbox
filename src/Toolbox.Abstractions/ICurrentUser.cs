namespace Toolbox.Abstractions;

/// <summary>Der angemeldete Nutzer der laufenden Anfrage.</summary>
public interface ICurrentUser
{
    Guid Id { get; }

    string Name { get; }

    /// <summary>
    /// Ob ein Admin ihm diese Rolle des Moduls gegeben hat. Rollen nennt ein Modul in module.json, durchsetzen muss es sie
    /// selbst. Module, die noch im Kern laufen, haben keine.
    /// </summary>
    bool HasRole(string role);
}
