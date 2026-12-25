using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Toolbox.Dokumente;

/// <summary>
/// Das Programm qpdf. Seine Fehlertexte nennen Inhalte des PDFs; sie bleiben deshalb hier und gehen weder an den Nutzer
/// noch ins Log.
/// </summary>
internal static class Qpdf
{
    /// <summary>So endet es, wenn es mit dem PDF nichts anfangen kann, und bei Fragen auch für "nein".</summary>
    public const int Failed = 2;

    /// <summary>So endet eine Frage, wenn das PDF beschädigt ist, aber lesbar.</summary>
    public const int Repaired = 3;

    // Fest, damit nichts anderes mit diesem Namen startet.
    private static readonly string[] Places = ["/usr/bin/qpdf", "/opt/homebrew/bin/qpdf", "/usr/local/bin/qpdf"];

    /// <exception cref="InvalidOperationException">Es ist nicht installiert.</exception>
    public static string Program
        => Array.Find(Places, File.Exists)
            ?? throw new InvalidOperationException("qpdf fehlt. Am Mac: brew install qpdf. Unter Ubuntu und Debian: apt install qpdf");

    /// <summary>Stellt eine Frage zu einem PDF. Bei den Fehlern stehen auch Warnungen.</summary>
    public static (int Code, string Answer, string Errors) Ask(string question, string file)
    {
        var answer = new MemoryStream();
        var (code, errors) = Run(answer, [file, question]);
        return (code, Encoding.UTF8.GetString(answer.ToArray()), errors);
    }

    /// <summary>Stellt eine Frage, auf die qpdf mit JSON antwortet.</summary>
    /// <exception cref="InvalidOperationException">Es gab keine Antwort.</exception>
    public static JsonElement AskJson(string file, params IEnumerable<string> arguments)
    {
        var answer = new MemoryStream();
        var (code, _) = Run(answer, [file, "--json=2", .. arguments]);
        return code is 0 or Repaired ? JsonElement.Parse(answer.GetBuffer().AsSpan(0, (int)answer.Length)) : throw Unexpected(code);
    }

    /// <summary>Ersetzt ein PDF durch das, was qpdf daraus macht.</summary>
    public static void Rewrite(string file, params IEnumerable<string> arguments)
    {
        var changed = $"{file}.neu";
        using (var target = File.Create(changed))
            Write(target, [file, .. arguments]);
        // Beide zugleich haben in /tmp gerade noch Platz, mehr nicht.
        File.Move(changed, file, overwrite: true);
    }

    /// <summary>Schreibt das neue PDF Stück für Stück nach <paramref name="result"/>, ohne Umweg über eine Datei.</summary>
    /// <exception cref="InvalidOperationException">Es wurde nicht fertig; dann steht womöglich nur ein Teil da.</exception>
    public static void Write(Stream result, params IEnumerable<string> arguments)
    {
        // Was es dabei repariert, zählt hier als gelungen.
        var (code, _) = Run(result, ["--warning-exit-0", "--no-warn", .. arguments, "-"]);
        if (code != 0)
            throw Unexpected(code);
    }

    public static InvalidOperationException Unexpected(int code) => new($"qpdf endete mit Code {code}.");

    private static (int Code, string Errors) Run(Stream output, string[] arguments)
    {
        var start = new ProcessStartInfo(Program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        // Gleichzeitig lesen: Ist eine der beiden Leitungen voll, bleibt es sonst stehen.
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return (process.ExitCode, errors.Result);
    }
}
