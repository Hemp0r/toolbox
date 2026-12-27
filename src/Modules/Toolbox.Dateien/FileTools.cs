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
            "Lists the user's stored files with name, size in bytes and expiry, newest first. The user can upload and "
            + "download files on the Toolbox website under “Files”; there is no tool for it.",
            (FileService files, CancellationToken ct) => files.ListAsync(ct));

        tools.Write("dateien_delete", "Deletes a stored file for good.",
            async ([Description("ID from dateien_list")] Guid id, FileService files, CancellationToken ct) =>
            {
                await files.DeleteAsync(id, ct);
                return T($"Deleted.").ToString();
            },
            destructive: true);
    }
}
