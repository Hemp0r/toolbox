using System.Collections.Concurrent;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

/// <summary>Die Inhalte auf der Platte, je Datei "&lt;id&gt;.datei". Andere Dateien im Ordner fasst er nicht an.</summary>
internal sealed class FileStore
{
    private const string Extension = ".datei";

    private readonly string _directory;
    private readonly ConcurrentDictionary<Guid, bool> _writing = new();

    /// <summary>Legt den Ordner an und prüft, ob er beschreibbar ist.</summary>
    public FileStore(string directory)
    {
        _directory = directory;
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():n}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(
                $"The folder \"{directory}\" is not writable. Please check its owner and permissions.", ex);
        }
    }

    public void Create(Guid id) => new FileStream(PathOf(id), FileMode.CreateNew).Dispose();

    /// <exception cref="RejectedException">Der Inhalt fehlt.</exception>
    public FileStream OpenRead(Guid id) => Open(id, FileAccess.Read);

    public void Delete(Guid id) => File.Delete(PathOf(id));

    /// <summary>Schreibt ab <paramref name="offset"/>, höchstens <paramref name="limit"/> Bytes.</summary>
    /// <returns>Die Zahl der Bytes; null, wenn mehr kamen als erlaubt.</returns>
    public async Task<long?> WriteAsync(Guid id, long offset, long limit, Stream source, CancellationToken ct)
    {
        await using var file = Open(id, FileAccess.Write);
        file.Position = offset;
        var buffer = new byte[81920];
        long written = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            if (written + read > limit)
                return null;
            try
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            // ENOSPC unter Linux und macOS, ERROR_DISK_FULL unter Windows.
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 28 or 112)
            {
                throw new RejectedException(T($"There is no space left on the server."), 507);
            }
            written += read;
        }
        return written;
    }

    /// <returns>null, solange schon jemand in diese Datei schreibt.</returns>
    public IDisposable? TryLock(Guid id) => _writing.TryAdd(id, true) ? new Lock(this, id) : null;

    /// <param name="before">Nur Dateien, die seitdem nicht mehr geändert wurden.</param>
    public Guid[] List(DateTime before)
        => [.. Directory.EnumerateFiles(_directory, $"*{Extension}")
            .Where(path => File.GetLastWriteTimeUtc(path) < before)
            .Select(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "n", out var id) ? id : (Guid?)null)
            .OfType<Guid>()];

    private FileStream Open(Guid id, FileAccess access)
    {
        try
        {
            // Mit "Delete" lässt sich eine Datei auch während eines Downloads löschen.
            return new FileStream(
                PathOf(id), FileMode.Open, access, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        }
        catch (FileNotFoundException)
        {
            throw RejectedException.NotFound();
        }
    }

    private string PathOf(Guid id) => Path.Combine(_directory, $"{id:n}{Extension}");

    private sealed class Lock(FileStore store, Guid id) : IDisposable
    {
        public void Dispose() => store._writing.TryRemove(id, out _);
    }
}
