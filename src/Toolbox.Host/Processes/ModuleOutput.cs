using System.Text;

namespace Toolbox.Host.Processes;

/// <summary>
/// Bringt die Ausgabe eines Moduls ins Log und hebt die letzten Zeilen auf. Gekürzt und begrenzt, denn ein Modul kann
/// schreiben, so viel es will.
/// </summary>
public sealed class ModuleOutput(string moduleId, ILogger logger, TimeProvider time)
{
    private const int MaxLineLength = 2_000;
    private const int MaxLinesPerMinute = 100;
    private const int KeptLines = 50;

    private readonly Lock _lock = new();
    private readonly Queue<string> _kept = new();
    private DateTimeOffset _minute;
    private int _logged;
    private int _skipped;

    /// <summary>Die letzten 50 Zeilen, auch die im Log ausgelassenen.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lock)
                return [.. _kept];
        }
    }

    /// <summary>Liest bis zum Ende. Ohne ReadLine: Das sammelte eine endlose Zeile ganz im Speicher.</summary>
    public async Task ReadAsync(TextReader reader)
    {
        var line = new StringBuilder(MaxLineLength);
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory())) > 0)
            foreach (var c in buffer.AsSpan(0, read))
            {
                if (c is '\n')
                    Finish(line);
                else if (line.Length < MaxLineLength && c is not '\r')
                    // Steuerzeichen könnten im Terminal Zeilen vortäuschen, wenn jemand das Log ansieht.
                    line.Append(char.IsControl(c) && c is not '\t' ? '?' : c);
            }
        Finish(line);
    }

    private void Finish(StringBuilder line)
    {
        if (line.Length > 0)
            Add(line.ToString());
        line.Clear();
    }

    private void Add(string line)
    {
        int skipped;
        lock (_lock)
        {
            if (_kept.Count == KeptLines)
                _kept.Dequeue();
            _kept.Enqueue(line);

            var now = time.GetUtcNow();
            if (now - _minute >= TimeSpan.FromMinutes(1))
                (_minute, _logged, skipped, _skipped) = (now, 0, _skipped, 0);
            else
                skipped = 0;
            if (++_logged > MaxLinesPerMinute)
            {
                _skipped++;
                return;
            }
        }

        if (skipped > 0)
            logger.LogWarning("Modul {ModuleId}: {Skipped} weitere Zeilen ausgelassen", moduleId, skipped);
        logger.LogInformation("Modul {ModuleId}: {Output}", moduleId, line);
    }
}
