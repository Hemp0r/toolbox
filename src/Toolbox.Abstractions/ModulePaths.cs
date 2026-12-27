namespace Toolbox.Abstractions;

/// <summary>Die Ordner eines Moduls im eigenen Prozess. Es bekommt sie als Dienst.</summary>
/// <param name="Data">Bleibt erhalten. Die Datenbank des Moduls liegt auch hier.</param>
/// <param name="Temp">Für Zwischendateien, bei jedem Start leer, klein und im Arbeitsspeicher.</param>
public sealed record ModulePaths(string Data, string Temp);
