using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using Toolbox.Texts;

namespace Toolbox.Worker;

/// <summary>Eine Ablehnung, deren Text der Nutzer sieht. Der Vertrag der Toolbox fehlt in diesem Prozess.</summary>
/// <param name="status">Der HTTP-Status der Antwort.</param>
public sealed class WorkerException(string message, int status = 400) : Exception(message)
{
    public WorkerException(Text explanation, int status = 400) : this(explanation.ToString(), status)
    {
    }

    public int Status { get; } = status;
}

/// <summary>
/// Das Gegenstück zu <c>IHeavyWork</c>: läuft im eigenen Prozess, liest die Eingabe von der Standardeingabe und schreibt
/// das Ergebnis auf die Standardausgabe. Jedes Modul bringt seine eigene Fassung mit, auch eine ältere. Deshalb dürfen
/// sich die Bytes und das letzte Argument nie ändern.
/// </summary>
public static partial class WorkerProgram
{
    /// <summary>Das erste Byte der Ausgabe: danach folgt das Ergebnis.</summary>
    public const byte Result = 0;

    /// <summary>Das erste Byte der Ausgabe: danach folgen Status, Zeilenumbruch und Meldung.</summary>
    public const byte Rejection = 1;

    /// <summary>Die Umgebungsvariable mit der Sprache des Nutzers, "en" oder "de". Sie fehlt, wenn eine ältere Toolbox startet.</summary>
    public const string Language = "TOOLBOX_LANGUAGE";

    /// <summary>Erledigt genau eine Aufgabe. Der Rückgabewert ist der von <c>Main</c>.</summary>
    /// <param name="args">Die von <c>Main</c>. Das letzte ist die Länge der Eingabe, 0 für unbekannt.</param>
    /// <param name="work">
    /// Bekommt die Argumente aus <c>HeavyJob</c>, die ganze Eingabe und das Ziel für das Ergebnis. Lehnt mit
    /// <see cref="WorkerException"/> ab; ist schon etwas geschrieben, sieht der Nutzer den Text nicht mehr.
    /// </param>
    public static int Run(string[] args, Action<string[], ArraySegment<byte>, Stream> work)
    {
        if (args is not [.. var arguments, var last]
            || !int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            Console.Error.WriteLine("This program is started by Toolbox only.");
            return 2;
        }

        PreferToDie();
        if (Environment.GetEnvironmentVariable(Language) is { Length: > 0 } language)
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        using var stdout = Console.OpenStandardOutput();
        var output = new Output(stdout);
        try
        {
            work(arguments, Read(length), output);
            // Auch ein leeres Ergebnis ist eines.
            output.Start();
            return 0;
        }
        catch (WorkerException ex) when (!output.Started)
        {
            stdout.WriteByte(Rejection);
            stdout.Write(Encoding.UTF8.GetBytes($"{ex.Status}\n{ex.Message}"));
            return 0;
        }
        catch (Exception ex)
        {
            // Nichts mehr schreiben: Es hinge am halben Ergebnis. Am Code sieht die Toolbox, dass es nicht fertig ist.
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    /// <summary>
    /// Gibt freien Speicher an das System zurück. Von selbst behalten ihn .NET und die C-Bibliothek für später, und beim
    /// nächsten großen Schritt fehlte er dann im Container.
    /// </summary>
    public static void ReleaseMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (!OperatingSystem.IsLinux())
            return;
        try
        {
            _ = MallocTrim(0);
        }
        catch (EntryPointNotFoundException)
        {
            // Gibt es nur in der glibc, nicht unter Alpine.
        }
    }

    [LibraryImport("libc", EntryPoint = "malloc_trim")]
    private static partial int MallocTrim(nuint pad);

    /// <summary>Reicht der Speicher des Containers nicht, soll Linux diesen Prozess beenden und nicht die Toolbox.</summary>
    private static void PreferToDie()
    {
        if (!OperatingSystem.IsLinux())
            return;
        try
        {
            File.WriteAllText("/proc/self/oom_score_adj", "1000");
        }
        catch (UnauthorizedAccessException)
        {
            // Als Kind eines abgeschotteten Moduls. Dann gilt dessen Wert weiter, und der liegt über dem der Toolbox.
        }
    }

    private static ArraySegment<byte> Read(int length)
    {
        using var stdin = Console.OpenStandardInput();
        // Mit bekannter Größe wächst der Puffer nicht, und es bleibt keine halb so große Kopie liegen.
        var buffer = new MemoryStream(length);
        stdin.CopyTo(buffer);
        return new ArraySegment<byte>(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Reicht das Ergebnis gleich weiter, statt es erst ganz zu sammeln.</summary>
    private sealed class Output(Stream stdout) : Stream
    {
        public bool Started { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Start()
        {
            if (Started)
                return;
            // Zuerst merken: Scheitert schon dieses Byte, darf keine Ablehnung mehr folgen.
            Started = true;
            stdout.WriteByte(Result);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Start();
            stdout.Write(buffer);
        }

        public override void Flush() => stdout.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
