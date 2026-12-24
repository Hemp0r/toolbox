using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform.Linux;

/// <summary>
/// Der Secret Service über das Programm „secret-tool“. Das Token geht nur über Eingabe und Ausgabe: Argumente
/// kann jeder auf dem Rechner lesen.
/// </summary>
/// <param name="name">Woran der Eintrag zu erkennen ist.</param>
public sealed class SecretTool(string name, string program = "secret-tool") : ISecretStore
{
    private string[] Item => ["application", name];

    public void Check() => SecretStoreCheck.Run(name, probe => new SecretTool(probe, program));

    public string? Read()
    {
        var (exitCode, output, errors) = Run(["lookup", .. Item]);
        if (exitCode == 0)
            return output;
        // Nichts gefunden: ohne Meldung.
        return errors.Length == 0 ? null : throw Failed();
    }

    public void Write(string token)
    {
        if (Run(["store", "--label=Toolbox", .. Item], token).ExitCode != 0)
            throw Failed();
    }

    public void Delete()
    {
        var (exitCode, _, errors) = Run(["clear", .. Item]);
        if (exitCode != 0 && errors.Length > 0)
            throw Failed();
    }

    // Ohne die Meldung des Programms: sie ist englisch und hilft hier nicht weiter.
    private static SecretStoreException Failed() => new("Der Schlüsselbund ist gesperrt oder läuft nicht.");

    private (int ExitCode, string Output, string Errors) Run(string[] arguments, string input = "")
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Es ist schon beendet; warum, sagt der Exitcode.
            }
            process.WaitForExit();
            return (process.ExitCode, output.Result, errors.Result);
        }
        catch (Win32Exception ex)
        {
            throw new SecretStoreException("Das Programm „secret-tool“ fehlt. Installiere es und versuche es noch einmal.", ex);
        }
    }
}
