namespace Toolbox.Web;

/// <summary>Ordnet eine Seite in Leiste und Reiter ein.</summary>
/// <param name="area">Die Adresse des Bereichs aus <see cref="Areas"/>, leer für die Startseite.</param>
/// <param name="tab">So heißt die Seite als Reiter.</param>
/// <param name="order">Reihenfolge der Reiter, die erste Seite des Bereichs hat 0.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ToolPageAttribute(string area, string tab, int order = 0) : Attribute
{
    public string Area { get; } = area;
    public string Tab { get; } = tab;
    public int Order { get; } = order;
}
