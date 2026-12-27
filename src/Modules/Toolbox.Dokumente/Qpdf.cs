using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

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

    /// <summary>So viele Ebenen darf ein Objekt haben. Bei mehr als etwa 500 gibt qpdf selbst auf.</summary>
    private const int MaxDepth = 1000;

    // Fest, damit nichts anderes mit diesem Namen startet.
    private static readonly string[] Places = ["/usr/bin/qpdf", "/opt/homebrew/bin/qpdf", "/usr/local/bin/qpdf"];

    /// <exception cref="InvalidOperationException">Es ist nicht installiert.</exception>
    public static string Program
        => Array.Find(Places, File.Exists)
            ?? throw new InvalidOperationException("qpdf is missing. On a Mac: brew install qpdf. On Ubuntu and Debian: apt install qpdf");

    /// <summary>Stellt eine Frage zu einem PDF. Bei den Fehlern stehen auch Warnungen.</summary>
    public static (int Code, string Answer, string Errors) Ask(string question, string file)
    {
        var answer = new MemoryStream();
        var (code, errors) = Run(output => output.CopyTo(answer), [file, question]);
        return (code, Encoding.UTF8.GetString(answer.ToArray()), errors);
    }

    /// <summary>Stellt eine Frage, auf die qpdf mit JSON antwortet.</summary>
    /// <exception cref="InvalidOperationException">Es gab keine Antwort.</exception>
    public static JsonElement AskJson(string file, params IEnumerable<string> arguments)
    {
        var answer = new MemoryStream();
        var (code, _) = Run(output => output.CopyTo(answer), [file, "--json=2", .. arguments]);
        return code is 0 or Repaired ? JsonElement.Parse(
            answer.GetBuffer().AsSpan(0, (int)answer.Length), new JsonDocumentOptions { MaxDepth = MaxDepth }) : throw Unexpected(code);
    }

    /// <summary>
    /// Geht alle Objekte eines PDFs durch, eines nach dem anderen: Als eine einzige Antwort bräuchten sie bei großen PDFs
    /// zu viel Speicher.
    /// </summary>
    /// <param name="found">Bekommt die Nummer, etwa "7 0 R" oder "trailer", und den Inhalt. Er gilt nur bis zum nächsten.</param>
    /// <exception cref="InvalidOperationException">Es gab keine Antwort.</exception>
    public static void ReadObjects(string file, Action<string, JsonElement> found)
    {
        var (code, _) = Run(
            output => ReadObjects(output, found), [file, "--json=2", "--json-key=qpdf", "--json-stream-data=none"]);
        if (code is not (0 or Repaired))
            throw Unexpected(code);
    }

    private static void ReadObjects(Stream source, Action<string, JsonElement> found)
    {
        var buffer = new byte[1 << 16];
        var filled = 0;
        // Ein großes Objekt immer wieder von vorne zu lesen, dauerte bei jedem Stück länger.
        var enough = 0;
        var state = new JsonReaderState(new JsonReaderOptions { MaxDepth = MaxDepth });
        for (var end = false; !end;)
        {
            if (filled == buffer.Length)
                Array.Resize(ref buffer, buffer.Length * 2);
            var read = source.Read(buffer, filled, buffer.Length - filled);
            filled += read;
            end = read == 0;
            if (filled < enough && !end)
                continue;

            enough = 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, filled), end, state);
            while (true)
            {
                var before = reader;
                if (!reader.Read())
                    break;
                // {"qpdf": [{…}, {"obj:1 0 R": …}]}
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 3)
                    continue;
                var name = reader.GetString()!;
                if (!JsonDocument.TryParseValue(ref reader, out var item))
                {
                    // Noch nicht ganz angekommen.
                    reader = before;
                    enough = filled * 2;
                    break;
                }
                using (item)
                {
                    if (name == "trailer" || name.StartsWith("obj:", StringComparison.Ordinal))
                        found(name.Replace("obj:", ""), item.RootElement);
                }
            }
            state = reader.CurrentState;
            var used = (int)reader.BytesConsumed;
            buffer.AsSpan(used, filled - used).CopyTo(buffer);
            filled -= used;
        }
    }

    /// <summary>Ändert einzelne Objekte und schreibt das PDF neu.</summary>
    /// <param name="changes">Unter "obj:7 0 R" oder "trailer" der neue Inhalt, wie qpdf ihn als JSON schreibt.</param>
    public static void Update(string file, IEnumerable<KeyValuePair<string, JsonObject>> changes, params string[] arguments)
    {
        var update = $"{file}.json";
        // Den Inhalt von Streams liest qpdf, wie er dasteht: Aus "+" in Base64 darf nicht "\u002B" werden.
        var plain = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using (var writer = new Utf8JsonWriter(File.Create(update), plain))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteStartArray("qpdf");
            writer.WriteStartObject();
            writer.WriteNumber("jsonversion", 2);
            writer.WriteEndObject();
            writer.WriteStartObject();
            foreach (var (name, content) in changes)
            {
                writer.WritePropertyName(name);
                content.WriteTo(writer);
            }
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        Rewrite(file, [$"--update-from-json={update}", .. arguments]);
        File.Delete(update);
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
        var (code, _) = Run(output => output.CopyTo(result), ["--warning-exit-0", "--no-warn", .. arguments, "-"]);
        if (code != 0)
            throw Unexpected(code);
    }

    public static InvalidOperationException Unexpected(int code) => new($"qpdf ended with code {code}.");

    private static (int Code, string Errors) Run(Action<Stream> read, string[] arguments)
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
        read(process.StandardOutput.BaseStream);
        process.WaitForExit();
        return (process.ExitCode, errors.Result);
    }
}
