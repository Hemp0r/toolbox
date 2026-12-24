using System.Text;

namespace Toolbox.Desktop.Platform.Linux;

/// <summary>Die Datei in ~/.config/autostart, nach der Desktop Entry Specification.</summary>
public static class DesktopEntry
{
    public static string Content(string program) => $"""
        [Desktop Entry]
        Type=Application
        Name=Toolbox
        Exec={Quote(program)}

        """;

    /// <summary>In Anführungszeichen; der umgekehrte Schrägstrich ist zweimal zu maskieren, als Zeichen und als Text.</summary>
    private static string Quote(string program)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in program)
        {
            quoted.Append(c switch
            {
                '\\' => @"\\\\",
                '"' or '`' or '$' => $@"\\{c}",
                '%' => "%%",
                _ => c.ToString(),
            });
        }
        return quoted.Append('"').ToString();
    }
}
