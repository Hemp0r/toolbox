namespace Toolbox.Web;

/// <summary>
/// Was eine Seite über einen Seitenwechsel behält, etwa eine Liste von Bildern. Wer das umsetzt, ist als Dienst
/// angemeldet und wird beim Abmelden geleert.
/// </summary>
public interface IPageState
{
    /// <summary>Entfernt alles, was der Nächste an diesem Browser nicht sehen darf.</summary>
    Task ClearAsync();
}
