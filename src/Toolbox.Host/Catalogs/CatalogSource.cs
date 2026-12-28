using System.Text;
using System.Text.Json;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Catalogs;

/// <param name="FetchedAt">Wann die Liste zuletzt geholt oder bestätigt wurde.</param>
/// <param name="Error">Warum der letzte Versuch scheiterte; null, wenn er klappte. Die Liste ist dann die von davor.</param>
public sealed record CatalogState(CatalogIndex? Index, DateTimeOffset? FetchedAt, Text? Error);

/// <summary>Holt die Liste einer Quelle und merkt sie sich, damit sie auch ohne Netz und nach einem Neustart da ist.</summary>
/// <param name="origin">Der Katalog oder ein eingetragenes Repository.</param>
/// <param name="list">Wo die toolbox.json liegt.</param>
/// <param name="file">Darin merkt sie sich der Kern.</param>
/// <param name="reach">Wohin die Quelle ihn schicken darf.</param>
/// <param name="atHome">Die Adresse lag beim Eintragen im Heimnetz.</param>
/// <param name="kept">false: Erst nach <see cref="Keep"/> schreibt sie auf die Platte.</param>
public sealed class CatalogSource(
    PackageOrigin origin, Uri list, string file, NetworkReach reach, HttpsDownload http, TimeProvider time, ILogger<CatalogSource> logger,
    bool atHome = false, bool kept = true) : IDisposable
{
    public const string DefaultAddress = "https://github.com/Hemp0r/toolbox-module/raw/katalog/toolbox.json";

    private const string Setting = "Modules:Catalog";
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _asking = new();
    private readonly Lock _writing = new();
    private bool _kept = kept;
    private Task? _running;
    private string? _etag;
    private Remembered? _remembered;
    private volatile CatalogState _state = new(null, null, null);
    private bool _loaded;

    public PackageOrigin Origin => origin;

    public NetworkReach Reach => reach;

    public bool AtHome => atHome;

    /// <summary>Wie sie auf der Seite heißt. Eine Adresse steht dort immer ganz.</summary>
    public Text Title => origin.Address is { } address ? Text.Verbatim(address["https://".Length..])
        : list.ToString() == DefaultAddress ? T($"Toolbox catalog") : T($"Catalog of {list.IdnHost}");

    /// <summary>Wohin die letzte Abfrage im Heimnetz geführt hätte.</summary>
    internal Uri? RefusedAtHome { get; private set; }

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
        lock (_asking)
        {
            // Der erste, der wartet, hat schon gefragt; auch der tägliche Dienst sieht das sofort.
            if (_running is not { IsCompleted: false })
            {
                AskedAt = time.GetUtcNow();
                _running = Task.Run(() => AskAsync(list), CancellationToken.None);
            }
            return _running.WaitAsync(ct);
        }
    }

    /// <summary>Die Adresse ist eingetragen: Ab jetzt überlebt die Liste einen Neustart.</summary>
    public void Keep()
    {
        lock (_writing)
            _kept = true;
        Remember();
    }

    /// <summary>Beendet die Quelle und löscht ihre Liste. Eine Abfrage, die noch läuft, schreibt danach nichts mehr.</summary>
    public void Forget()
    {
        Dispose();
        lock (_writing)
        {
            _kept = false;
            try
            {
                File.Delete(file + ".tmp");
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The remembered list {File} cannot be deleted: {Error}", file, ex.Message);
            }
        }
    }

    // Abgebrochen, aber nicht freigegeben: Eine Abfrage kann gerade erst danach greifen.
    public void Dispose() => _stopping.Cancel();

    private async Task AskAsync(Uri url)
    {
        Load();
        Languages.UseEnglish();
        RefusedAtHome = null;
        try
        {
            var answer = await http.ReadAsync(CatalogIndex.FileName, url, _etag, CatalogIndex.MaxBytes, Within, reach, _stopping.Token);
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
            Remember();
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // Der Server geht aus.
        }
        catch (Exception ex)
        {
            RefusedAtHome = (ex as PackageException)?.AtHome;
            var error = ex is PackageException { NotFound: true } ? T($"There is no {CatalogIndex.FileName} there.")
                : ex is PackageException ? Text.From(ex)
                : T($"The request failed. The log states the reason.");
            // Ohne Internet stünde es sonst jede Stunde da.
            if (error != _state.Error)
                logger.LogWarning(ex is PackageException ? null : ex, "The source {Address} is not reachable: {Error}", origin.Address ?? url.Host, error);
            _state = _state with { Error = error };
        }
    }

    private void Load()
    {
        lock (_stopping)
        {
            if (_loaded)
                return;
            _loaded = true;
            try
            {
                if (!File.Exists(file)
                    || JsonSerializer.Deserialize<Remembered>(File.ReadAllBytes(file), JsonSerializerOptions.Web) is not { Content: not null } saved
                    || saved.Address != list.ToString())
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

    private void Remember()
    {
        lock (_writing)
            if (_kept && _remembered is { } content)
                Write(content);
    }

    private void Write(Remembered content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(content, JsonSerializerOptions.Web));
            File.Move(file + ".tmp", file, overwrite: true);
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
