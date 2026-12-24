using System.ComponentModel;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

/// <summary>
/// Was KI-Agenten damit tun können. Inhalte bekommen sie nicht: die gingen als Text durch das Modell und zum KI-Anbieter.
/// </summary>
internal static class FileTools
{
    public static void MapFileTools(this ModuleTools tools)
    {
        tools.Read("dateien_list",
            "Listet die abgelegten Dateien des Nutzers mit Name, Größe in Bytes und Ablauf, neueste zuerst. Hoch- und "
                + "herunterladen kann der Nutzer selbst auf der Webseite der Toolbox unter „Dateien“, ein Werkzeug "
                + "dafür gibt es nicht.",
            (FileService files, CancellationToken ct) => files.ListAsync(ct));

        tools.Write("dateien_delete", "Löscht eine abgelegte Datei endgültig.",
            async ([Description("ID aus dateien_list")] Guid id, FileService files, CancellationToken ct) =>
            {
                await files.DeleteAsync(id, ct);
                return "Gelöscht.";
            },
            destructive: true);
    }
}
