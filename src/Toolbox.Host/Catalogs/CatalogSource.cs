using System.Text;
using System.Text.Json;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="FetchedAt">Wann die Liste zuletzt geholt oder bestätigt wurde.</param>
/// <param name="Error">Warum der letzte Versuch scheiterte; null, wenn er klappte. Die Liste ist dann die von davor.</param>
public sealed record CatalogState(CatalogIndex? Index, DateTimeOffset? FetchedAt, Text? Error);

/// <summary>Holt die Liste des Katalogs und merkt sie sich, damit sie auch ohne Netz und nach einem Neustart da ist.</summary>
/// <param name="address">null: Der Katalog ist ausgeschaltet.</param>
public sealed class CatalogSource(
    Uri? address, ModuleStorage storage, HttpsDownload http, TimeProvider time, ILogger<CatalogSource> logger) : IDisposable
{
    public const string DefaultAddress = "https://github.com/Hemp0r/toolbox/raw/katalog/toolbox.json";

    private const string Setting = "Modules:Catalog";
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _asking = new();
    private readonly string _file = Path.Combine(storage.Root, ".katalog", "liste.json");
    private Task? _running;
    private string? _etag;
    private Remembered? _remembered;
    private volatile CatalogState _state = new(null, null, null);
    private bool _loaded;

    public bool Enabled => address is not null;

    /// <summary>Die eigene Adresse legt der Betreiber fest, also darf sie auch im Heimnetz liegen.</summary>
    internal NetworkReach Reach { get; } = address is null ? NetworkReach.Internet : NetworkReach.InternetAnd(address);

    /// <summary>Fragt nie das Netz.</summary>
    public CatalogState State
    {
        get
        {
            Load();
            return _state;
        }
    }

    /// <summary>Für Tests: die laufende Abfrage.</summary>
    public Task Running
    {
        get
        {
            lock (_asking)
                return _running ?? Task.CompletedTask;
        }
    }

    /// <summary>Wann zuletzt gefragt wurde, seit dem Start und auch ohne Erfolg.</summary>
    internal DateTimeOffset? AskedAt { get; private set; }

    /// <returns>null, wenn der Katalog ausgeschaltet ist.</returns>
    /// <exception cref="InvalidOperationException">Weder an noch aus noch eine Adresse.</exception>
    public static Uri? ParseAddress(string? setting)
        => string.IsNullOrEmpty(setting) ? new Uri(DefaultAddress)
            : bool.TryParse(setting, out var enabled) ? enabled ? new Uri(DefaultAddress) : null
            : Uri.TryCreate(setting, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.UserInfo == "" ? url
            : throw new InvalidOperationException(
                $"The setting \"{Setting}\" must be true, false or the https address of a {CatalogIndex.FileName}.");

    /// <summary>Fragt jetzt. Scheitert es, steht der Grund in <see cref="State"/>. Läuft schon eine Abfrage, wartet es auf diese.</summary>
    public Task RefreshAsync(CancellationToken ct)
    {
        if (address is null)
            return Task.CompletedTask;
        lock (_asking)
        {
            if (_running is not { IsCompleted: false })
                _running = Task.Run(() => AskAsync(address), CancellationToken.None);
            return _running.WaitAsync(ct);
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private async Task AskAsync(Uri url)
    {
        Load();
        AskedAt = time.GetUtcNow();
        Languages.UseEnglish();
        try
        {
            var answer = await http.ReadAsync(CatalogIndex.FileName, url, _etag, CatalogIndex.MaxBytes, Within, Reach, _stopping.Token);
            var now = time.GetUtcNow();
            if (answer is null)
            {
                _remembered = _remembered! with { FetchedAt = now };
                _state = new CatalogState(_state.Index, now, null);
            }
            else
            {
                _state = new CatalogState(CatalogIndex.Parse(answer.Content), now, null);
                _etag = answer.ETag;
                _remembered = new Remembered(url.ToString(), now, answer.ETag, Encoding.UTF8.GetString(answer.Content));
            }
            Remember(_remembered);
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // Der Server geht aus.
        }
        catch (Exception ex)
        {
            var error = ex is PackageException { NotFound: true } ? T($"There is no {CatalogIndex.FileName} there.")
                : ex is PackageException ? Text.From(ex)
                : T($"The request failed. The log states the reason.");
            // Ohne Internet stünde es sonst jede Stunde da.
            if (error != _state.Error)
                logger.LogWarning(ex is PackageException ? null : ex, "The catalog at {Host} is not reachable: {Error}", url.Host, error);
            _state = _state with { Error = error };
        }
    }

    private void Load()
    {
        lock (_stopping)
        {
            if (_loaded || address is null)
                return;
            _loaded = true;
            try
            {
                if (!File.Exists(_file)
                    || JsonSerializer.Deserialize<Remembered>(File.ReadAllBytes(_file), JsonSerializerOptions.Web) is not { Content: not null } saved
                    || saved.Address != address.ToString())
                    return;
                _state = new CatalogState(CatalogIndex.Parse(Encoding.UTF8.GetBytes(saved.Content)), saved.FetchedAt, null);
                (_remembered, _etag) = (saved, saved.ETag);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or PackageException)
            {
                logger.LogWarning("The remembered catalog list is not readable and will be fetched again: {Error}", ex.Message);
            }
        }
    }

    private void Remember(Remembered content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(content, JsonSerializerOptions.Web));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bis zum nächsten Neustart geht es auch so.
            logger.LogWarning("The catalog list cannot be remembered: {Error}", ex.Message);
        }
    }

    /// <param name="Address">Eine Liste von woanders gilt nicht.</param>
    private sealed record Remembered(string Address, DateTimeOffset FetchedAt, string? ETag, string Content);
}
