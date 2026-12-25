using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.JSInterop;

namespace Toolbox.Web;

public enum ImageState
{
    /// <summary>Gewählt, wartet auf "Start".</summary>
    Ready,
    Waiting,
    Converting,
    Done,
    Failed,
}

/// <summary>Eine gewählte Datei; ihr Inhalt liegt in wwwroot/images.js.</summary>
public sealed class ImageItem(int id, string name, long size)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
    public long Size { get; } = size;
    public ImageState State { get; set; }
    public long ResultSize { get; set; }
    public string? Error { get; set; }

    /// <summary>Ob ein neuer Versuch helfen kann, etwa nach einer Störung im Netz.</summary>
    public bool CanRetry { get; set; }
}

public sealed record PickedFile(int Id, string Name, long Size);

/// <param name="Status">Der HTTP-Status; 0 ohne Antwort, -1 nach einem Abbruch.</param>
public sealed record ConvertResult(int Status, long Size, string? Detail);

public sealed record ZipEntry(int Id, string Name);

/// <summary>
/// Die Bilder der Seite "Bilder" und ihr Durchgang, eines nach dem anderen. Hier statt auf der Seite, damit beides
/// einen Wechsel zu den Snippets übersteht.
/// </summary>
public sealed class ImageQueue(IJSRuntime js) : IPageState
{
    public const int MaxImages = 50;
    public const long MaxBytes = 30_000_000;

    private const string SignedOut =
        "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Start“.";

    private readonly List<ImageItem> _items = [];
    private string _format = "jpeg";
    private bool _stripMetadata;
    private bool _stop;

    public event Action? Changed;

    public IReadOnlyList<ImageItem> Items => _items;

    public bool Running { get; private set; }

    /// <summary>Was die ganze Auswahl betrifft, nicht nur ein Bild.</summary>
    public string? Error { get; private set; }

    public int DoneCount => _items.Count(i => i.State == ImageState.Done);

    public bool CanStart => !Running && _items.Any(IsOpen);

    public string Format => _format;

    public bool StripMetadata => _stripMetadata;

    public Task SetFormatAsync(string format)
    {
        _format = format;
        return ForgetResultsAsync();
    }

    public Task SetStripMetadataAsync(bool strip)
    {
        _stripMetadata = strip;
        return ForgetResultsAsync();
    }

    [JSInvokable]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(PickedFile))]
    public async Task AddAsync(PickedFile[] files)
    {
        var free = Math.Max(0, MaxImages - _items.Count);
        foreach (var file in files.Take(free))
        {
            var tooLarge = file.Size > MaxBytes;
            _items.Add(new ImageItem(file.Id, file.Name, file.Size)
            {
                State = tooLarge ? ImageState.Failed : ImageState.Ready,
                Error = tooLarge ? $"Zu groß: {Megabytes(file.Size)}, erlaubt sind 30 MB je Bild." : null,
            });
        }
        Error = files.Length > free
            ? $"Mehr als {MaxImages} Bilder gehen nicht auf einmal. {files.Length - free} sind nicht dabei."
            : null;
        Changed?.Invoke();
        foreach (var file in files.Skip(free))
            await CallAsync("remove", file.Id);
    }

    public async Task RemoveAsync(ImageItem item)
    {
        _items.Remove(item);
        Error = null;
        Changed?.Invoke();
        await CallAsync("remove", item.Id);
    }

    public async Task ClearAsync()
    {
        _stop = true;
        _items.Clear();
        Error = null;
        Changed?.Invoke();
        await CallAsync("clear");
    }

    public async Task AbortAsync()
    {
        _stop = true;
        await CallAsync("abort");
    }

    public async Task RunAsync()
    {
        if (!CanStart)
            return;

        Running = true;
        _stop = false;
        Error = null;
        foreach (var item in _items.Where(IsOpen))
            (item.State, item.Error, item.CanRetry) = (ImageState.Waiting, null, false);

        var url = $"api/bilder/convert?to={_format}&stripMetadata={(_stripMetadata ? "true" : "false")}";
        while (!_stop && _items.Find(i => i.State == ImageState.Waiting) is { } next)
        {
            next.State = ImageState.Converting;
            Changed?.Invoke();
            Apply(next, await ConvertAsync(next.Id, url));
            // Inzwischen geleert: dann darf auch das Ergebnis nicht liegen bleiben.
            if (!_items.Contains(next))
                await CallAsync("remove", next.Id);
        }

        foreach (var item in _items.Where(i => i.State == ImageState.Waiting))
            item.State = ImageState.Ready;
        Running = false;
        Changed?.Invoke();
    }

    public Task DownloadAsync(ImageItem item) => CallAsync("download", item.Id, ResultName(item));

    public async Task DownloadAllAsync()
    {
        Error = null;
        var entries = ZipEntries();
        var saved = false;
        try
        {
            saved = await js.InvokeAsync<bool>("toolbox.images.zip", entries, "bilder.zip");
            if (!saved)
                Error = "Zusammen sind die Bilder zu groß für ein ZIP. Lade sie einzeln herunter.";
        }
        catch (JSException)
        {
            Error = "Das ZIP ließ sich nicht erstellen. Lade die Bilder einzeln herunter.";
        }
        Changed?.Invoke();
    }

    /// <summary>Größen wie in Finder und Explorer mit Komma, unabhängig von der Sprache des Browsers.</summary>
    public static string Megabytes(long bytes)
        => (Math.Max(bytes, 50_000) / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " MB";

    private static bool IsOpen(ImageItem item)
        => item.State == ImageState.Ready || item is { State: ImageState.Failed, CanRetry: true };

    private void Apply(ImageItem item, ConvertResult result)
    {
        switch (result.Status)
        {
            case 200:
                (item.State, item.ResultSize) = (ImageState.Done, result.Size);
                break;
            case -1:
                item.State = ImageState.Ready;
                break;
            case 401:
                item.State = ImageState.Ready;
                Error = SignedOut;
                _stop = true;
                break;
            default:
                item.State = ImageState.Failed;
                // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
                item.CanRetry = result.Status is 0 or 502 or 503 or 504 or (>= 520 and <= 530);
                item.Error = result.Detail ?? (item.CanRetry
                    ? "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal."
                    : result.Status switch
                    {
                        403 => "Dafür fehlt die Berechtigung.",
                        404 => "Das Modul „bilder“ ist nicht aktiv.",
                        413 => "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).",
                        _ => $"Unerwartete Antwort (Status {result.Status}).",
                    });
                break;
        }
    }

    private async Task<ConvertResult> ConvertAsync(int id, string url)
    {
        try
        {
            return await js.InvokeAsync<ConvertResult>("toolbox.images.convert", id, url);
        }
        catch (JSException)
        {
            return new ConvertResult(0, 0, null);
        }
    }

    // Fertige Bilder hätten sonst noch das alte Format.
    private async Task ForgetResultsAsync()
    {
        var done = _items.Where(i => i.State == ImageState.Done).ToList();
        foreach (var item in done)
            item.State = ImageState.Ready;
        Changed?.Invoke();
        foreach (var item in done)
            await CallAsync("forgetResult", item.Id);
    }

    private string ResultName(ImageItem item)
        => $"{Path.GetFileNameWithoutExtension(item.Name)}.{(_format == "jpeg" ? "jpg" : _format)}";

    // Windows und macOS unterscheiden Groß- und Kleinschreibung nicht, gleiche Namen überschrieben sich.
    private List<ZipEntry> ZipEntries()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ZipEntry>();
        foreach (var item in _items.Where(i => i.State == ImageState.Done))
        {
            var name = ResultName(item);
            for (var number = 2; !used.Add(name); number++)
                name = $"{Path.GetFileNameWithoutExtension(ResultName(item))} ({number}){Path.GetExtension(name)}";
            entries.Add(new ZipEntry(item.Id, name));
        }
        return entries;
    }

    private async Task CallAsync(string function, params object?[] args)
    {
        try
        {
            await js.InvokeVoidAsync($"toolbox.images.{function}", args);
        }
        catch (JSException)
        {
            // Betrifft nur den Speicher im Browser; die Liste stimmt trotzdem.
        }
    }
}
