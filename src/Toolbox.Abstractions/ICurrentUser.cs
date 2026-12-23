namespace Toolbox.Abstractions;

/// <summary>Der angemeldete Nutzer der laufenden Anfrage.</summary>
public interface ICurrentUser
{
    Guid Id { get; }

    string Name { get; }
}
