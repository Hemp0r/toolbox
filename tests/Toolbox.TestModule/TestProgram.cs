using System.Collections;
using System.Text;
using Toolbox.Worker;

namespace Toolbox.TestModule;

/// <summary>Das Programm hinter "POST /heavy": Das erste Argument sagt, wie es sich verhält.</summary>
internal static class TestProgram
{
    public static int Main(string[] args)
    {
        switch (args[0])
        {
            // Beide enden, ohne die Eingabe zu lesen.
            case "crash":
                return 3;
            case "reject":
                using (var stdout = Console.OpenStandardOutput())
                    stdout.Write([WorkerProgram.Rejection, .. "415\nTestablehnung"u8]);
                return 0;
            case "noise":
                Console.Write("Eine Bibliothek schreibt etwas dazwischen.");
                return 0;
            default:
                return WorkerProgram.Run(args, Work);
        }
    }

    private static void Work(string[] args, ArraySegment<byte> input, Stream output)
    {
        var path = args[1];
        switch (args[0])
        {
            case "echo":
                output.Write(input);
                break;
            case "halfway":
                output.Write(new byte[100_000]);
                throw new WorkerException("Zu spät für eine Ablehnung.");
            case "env":
                var names = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => (string)e.Key);
                output.Write(Encoding.UTF8.GetBytes(string.Join('\n', names)));
                break;
            case "log":
                File.AppendAllText(path, "start\n");
                Thread.Sleep(300);
                File.AppendAllText(path, "end\n");
                break;
            case "stuck":
                output.Write(new byte[10]);
                goto case "hold";
            case "hold":
                File.WriteAllText(path, "");
                while (!File.Exists(path + ".go"))
                    Thread.Sleep(20);
                break;
            default:
                throw new ArgumentException($"Unbekannt: {args[0]}");
        }
    }
}
