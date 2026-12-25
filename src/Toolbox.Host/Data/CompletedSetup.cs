namespace Toolbox.Host.Data;

/// <summary>Die eine Zeile entsteht beim Abschließen der Einrichtung; ein zweites Mal scheitert am Schlüssel.</summary>
public class CompletedSetup
{
    public const int TheOnlyId = 1;

    public int Id { get; set; } = TheOnlyId;
    public DateTime CompletedAt { get; set; }
    public Guid CompletedBy { get; set; }
}
