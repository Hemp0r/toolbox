using System.Globalization;
using System.Text;
using Toolbox.Worker;

namespace Toolbox.TestPackage;

/// <summary>Das Programm hinter "/heavy/echo": Das erste Argument sagt, was es tut, das zweite nennt eine Datei.</summary>
internal static class HeavyTasks
{
    public static int Run(string[] args) => WorkerProgram.Run(args, (own, input, output) =>
    {
        var path = own[1];
        switch (own[0])
        {
            case "echo":
                output.Write(input);
                break;
            case "reject":
                throw new WorkerException($"Testablehnung {CultureInfo.CurrentUICulture.Name}", 415);
            case "temp":
                var file = Path.Combine(Path.GetTempPath(), "datei");
                File.WriteAllText(file, "x");
                output.Write(Encoding.UTF8.GetBytes(file));
                break;
            // Nennt seine Nummer und schreibt 25 MB, so viel wie ein großes Bild.
            case "large":
                Announce(path);
                output.Write(new byte[25_000_000]);
                break;
            // Schreibt erst etwas und hängt dann.
            case "stuck":
                output.Write(new byte[10]);
                goto case "hold";
            // Nennt seine Nummer und bleibt, bis es "path.go" gibt.
            case "hold":
                Announce(path);
                while (!File.Exists(path + ".go"))
                    Thread.Sleep(20);
                break;
            default:
                throw new ArgumentException($"Unbekannt: {own[0]}");
        }
    });

    private static void Announce(string path)
    {
        File.WriteAllText(path + ".neu", $"{Environment.ProcessId}");
        File.Move(path + ".neu", path);
    }
}
