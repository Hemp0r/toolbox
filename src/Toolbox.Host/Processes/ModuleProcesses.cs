using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

public enum ModuleState
{
    /// <summary>Kein Prozess; der nächste Aufruf startet ihn.</summary>
    Asleep,
    Starting,
    Running,

    /// <summary>Dreimal in Folge nicht gestartet. Der Kern versucht es höchstens einmal je Minute.</summary>
    Broken,
}

/// <summary>Startet Module, wenn jemand sie braucht, und beendet sie, wenn lange niemand kommt.</summary>
public sealed class ModuleProcesses(IModuleLauncher launcher, TimeProvider time, ILogger<ModuleProcesses> logger)
    : IHostedService
{
    private const int MaxFailures = 3;

    private static readonly TimeSpan ReadyWithin = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CallerWaits = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KillAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MigrateWithin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryBroken = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Slot> _slots = new();
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>
    /// Startet das Modul, wenn nötig. Gleichzeitige Aufrufer teilen sich einen Start. Solange jemand das Ergebnis hält,
    /// schläft das Modul nicht ein.
    /// </summary>
    /// <exception cref="RejectedException">503: Es startet nicht oder nicht rechtzeitig.</exception>
    public async Task<ModuleLease> AcquireAsync(InstalledModule module, CancellationToken ct)
    {
        var slot = SlotOf(module.Id);
        using var patience = new CancellationTokenSource(CallerWaits, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(patience.Token, ct);
        while (true)
        {
            Task<bool> start;
            lock (slot)
            {
                if (_shutdown.IsCancellationRequested)
                    throw ModuleErrors.NotStarting(module);
                if (slot.Alive is { } run)
                {
                    run.Users++;
                    run.Uses++;
                    run.Idle?.Dispose();
                    run.Idle = null;
                    return new ModuleLease(run, lease => Release(slot, lease.Run));
                }
                if (slot.Start is null && slot.Failures >= MaxFailures && time.GetUtcNow() < slot.NextAttempt)
                    throw ModuleErrors.NotStarting(module);
                // Task.Run: Der Start gehört keinem Aufrufer und überlebt, wenn der erste geht.
                start = slot.Start ??= Task.Run(() => StartAsync(slot, module), CancellationToken.None);
            }

            try
            {
                if (!await start.WaitAsync(either.Token))
                    throw ModuleErrors.NotStarting(module);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw ModuleErrors.StillStarting(module);
            }
        }
    }

    /// <summary>Beendet das Modul, auch wenn es gerade etwas tut. Danach ist der Prozess weg.</summary>
    public async Task StopAsync(string moduleId, CancellationToken ct)
    {
        if (!_slots.TryGetValue(moduleId, out var slot))
            return;
        Task? pending;
        lock (slot)
            pending = slot.Start;
        if (pending is not null)
            await pending.WaitAsync(ct);
        lock (slot)
            pending = slot.Run is { } run ? BeginStop(slot, run) : slot.Stop;
        await pending.WaitAsync(ct);
    }

    /// <summary>Gibt das Modul zurück und beendet es gleich, wenn es nur für diesen einen Aufrufer lief.</summary>
    public async Task SleepAgainAsync(ModuleLease lease)
    {
        lease.Dispose();
        var slot = _slots.Values.FirstOrDefault(s => s.Run == lease.Run);
        if (slot is null)
            return;
        Task stop;
        lock (slot)
        {
            if (slot.Run != lease.Run || lease.Run.Uses > 1)
                return;
            stop = BeginStop(slot, lease.Run);
        }
        await stop;
    }

    public ModuleState StateOf(string moduleId)
    {
        if (!_slots.TryGetValue(moduleId, out var slot))
            return ModuleState.Asleep;
        lock (slot)
            return slot.Alive is not null ? ModuleState.Running
                : slot.Failures >= MaxFailures ? ModuleState.Broken
                : slot.Start is not null ? ModuleState.Starting
                : ModuleState.Asleep;
    }

    /// <summary>Warum der letzte Start scheiterte; null, wenn er gelang.</summary>
    public string? ErrorOf(string moduleId)
    {
        if (!_slots.TryGetValue(moduleId, out var slot))
            return null;
        lock (slot)
            return slot.Error;
    }

    /// <summary>Die letzten Zeilen, die das Modul ausgegeben hat.</summary>
    public IReadOnlyList<string> OutputOf(string moduleId)
        => _slots.TryGetValue(moduleId, out var slot) ? slot.Output.Lines : [];

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Beendet beim Ende des Kerns alle zugleich, damit nicht jedes hängende Modul 10 Sekunden kostet.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdown.CancelAsync();
        await Task.WhenAll(_slots.Keys.Select(id => StopAsync(id, CancellationToken.None)));
    }

    private Slot SlotOf(string id) => _slots.GetOrAdd(id, _ => new Slot(id, new ModuleOutput(id, logger, time)));

    private void Release(Slot slot, RunningModule run)
    {
        lock (slot)
        {
            if (--run.Users == 0 && slot.Run == run)
                ScheduleSleep(slot, run);
        }
    }

    private void ScheduleSleep(Slot slot, RunningModule run)
    {
        run.Idle?.Dispose();
        run.Idle = time.CreateTimer(_ =>
        {
            lock (slot)
                // Zwischen Ablauf und Sperre kann noch ein Aufrufer gekommen sein.
                if (run.Users == 0 && run.Idle is not null && slot.Run == run)
                    BeginStop(slot, run);
        }, null, IdleAfter, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Nur innerhalb der Sperre. Ab sofort bekommt niemand mehr diesen Prozess.</summary>
    private Task BeginStop(Slot slot, RunningModule run)
    {
        slot.Run = null;
        return slot.Stop = Task.Run(async () =>
        {
            // Ein Fehler darf hier nicht hinaus: Auf dieses Ende wartet jeder weitere Start.
            try
            {
                await EndAsync(run.Process);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Modul {ModuleId} ließ sich nicht sauber beenden", slot.ModuleId);
                await run.Process.Exited;
            }
            finally
            {
                run.Dispose();
            }
        });
    }

    private async Task EndAsync(IModuleProcess process)
    {
        process.RequestStop();
        try
        {
            await process.Exited.WaitAsync(KillAfter, time);
        }
        catch (TimeoutException)
        {
            await KillAsync(process);
        }
    }

    private static async Task KillAsync(IModuleProcess process)
    {
        process.Kill();
        await process.Exited;
    }

    /// <returns>Ob das Modul jetzt läuft. Wirft nie, den Grund hält <see cref="Slot.Error"/> fest.</returns>
    private async Task<bool> StartAsync(Slot slot, InstalledModule module)
    {
        RunningModule? run = null;
        string? error = null;
        try
        {
            Task stopping;
            RunningModule? crashed;
            lock (slot)
                (stopping, crashed, slot.Run) = (slot.Stop, slot.Run, null);
            // Nie zwei Prozesse auf denselben Daten.
            await stopping;
            if (crashed is not null)
            {
                logger.LogWarning("Modul {ModuleId} war beendet, Code {ExitCode}", module.Id, await crashed.Process.Exited);
                crashed.Dispose();
            }
            _shutdown.Token.ThrowIfCancellationRequested();

            Prepare(module);
            await EnsureDataAsync(slot, module);
            run = await LaunchAsync(slot, module);
        }
        catch (Exception ex)
        {
            error = ex is ModuleStartException ? ex.Message
                : _shutdown.IsCancellationRequested ? "Die Toolbox wird beendet."
                : $"Unerwarteter Fehler beim Start: {ex.Message}";
            logger.LogError(ex, "Modul {ModuleId} startet nicht: {Error}", module.Id, error);
        }

        lock (slot)
        {
            slot.Start = null;
            slot.Run = run;
            slot.Error = error;
            if (run is not null)
            {
                slot.Failures = 0;
                ScheduleSleep(slot, run);
            }
            else if (++slot.Failures >= MaxFailures)
            {
                slot.NextAttempt = time.GetUtcNow() + RetryBroken;
            }
        }
        if (run is not null)
            logger.LogInformation("Modul {ModuleId} {Version} läuft", module.Id, module.Manifest!.Version);
        return run is not null;
    }

    private static void Prepare(InstalledModule module)
    {
        // Folgt keinen Verknüpfungen, sondern entfernt sie nur.
        if (Directory.Exists(module.TempFolder))
            Directory.Delete(module.TempFolder, recursive: true);
        foreach (var folder in (string[])[module.TempFolder, module.DataFolder])
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(folder);
            else
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (System.Text.Encoding.UTF8.GetByteCount(module.Socket) > 100)
            throw new ModuleStartException(
                $"Der Pfad \"{module.Socket}\" ist für einen Socket zu lang. Stell mit Modules__TempDirectory einen kürzeren Ordner ein.");
    }

    private async Task EnsureDataAsync(Slot slot, InstalledModule module)
    {
        if (module.Manifest!.DataVersion is not { } expected)
            return;
        if (ModuleData.ReadVersion(module) is null)
            await MigrateAsync(slot, module);

        var version = ModuleData.ReadVersion(module)
            ?? throw new ModuleStartException($"Das Modul hat {ModuleProtocol.DatabaseFile} nicht eingerichtet.");
        if (version != expected)
            throw new ModuleStartException($"Die Daten sind auf Stand {version}, das Modul erwartet {expected}.");
    }

    private async Task MigrateAsync(Slot slot, InstalledModule module)
    {
        var process = Launch(slot, module, ModuleProtocol.ModeMigrate, NewSecret());
        try
        {
            var code = await process.Exited.WaitAsync(MigrateWithin, time, _shutdown.Token);
            if (code != 0)
                throw new ModuleStartException($"Die Daten ließen sich nicht einrichten, das Modul endete mit Code {code}.");
        }
        catch (TimeoutException ex)
        {
            throw new ModuleStartException("Das Einrichten der Daten dauerte länger als 10 Minuten.", ex);
        }
        finally
        {
            if (!process.Exited.IsCompleted)
                await KillAsync(process);
        }
    }

    private async Task<RunningModule> LaunchAsync(Slot slot, InstalledModule module)
    {
        var secret = NewSecret();
        var process = Launch(slot, module, ModuleProtocol.ModeServe, secret);
        var run = new RunningModule(process, module.Socket, secret);
        try
        {
            await WaitUntilReadyAsync(run, module);
            return run;
        }
        catch
        {
            await KillAsync(process);
            run.Dispose();
            throw;
        }
    }

    private IModuleProcess Launch(Slot slot, InstalledModule module, string mode, string secret)
    {
        try
        {
            return launcher.Start(new ModuleLaunch(module, mode, secret), slot.Output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new ModuleStartException($"Der Prozess ließ sich nicht starten: {ex.Message}", ex);
        }
    }

    private async Task WaitUntilReadyAsync(RunningModule run, InstalledModule module)
    {
        using var timeout = new CancellationTokenSource(ReadyWithin, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _shutdown.Token);
        while (true)
        {
            if (run.Process.Exited.IsCompleted)
                throw new ModuleStartException(
                    $"Das Modul hat sich beim Start beendet, Code {await run.Process.Exited}.");
            try
            {
                if (await ReadInfoAsync(run, either.Token) is { } info)
                {
                    if (info.Id != module.Id || info.Version != module.Manifest!.Version.ToString())
                        throw new ModuleStartException(
                            $"Das Modul meldet sich als \"{Short(info.Id)}\" {Short(info.Version)}, installiert ist "
                            + $"\"{module.Id}\" {module.Manifest!.Version}.");
                    return;
                }
                // Echte Zeit, auch wenn Tests die Uhr stellen: Hier wird nur gewartet, bis der Prozess so weit ist.
                await Task.Delay(TimeSpan.FromMilliseconds(25), either.Token);
            }
            catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
            {
                throw new ModuleStartException("Das Modul war nach 20 Sekunden nicht bereit.", ex);
            }
        }
    }

    /// <returns>null, solange noch niemand antwortet.</returns>
    private static async Task<ModuleInfo?> ReadInfoAsync(RunningModule run, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + ModuleProtocol.InfoPath);
            using var response = await run.Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new ModuleStartException($"Das Modul antwortet auf {ModuleProtocol.InfoPath} mit {(int)response.StatusCode}.");
            await response.Content.LoadIntoBufferAsync(MaxInfoBytes, ct);
            return await response.Content.ReadFromJsonAsync<ModuleInfo>(ct);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            throw new ModuleStartException($"Die Antwort auf {ModuleProtocol.InfoPath} ist ungültig.", ex);
        }
    }

    // Eine Liste von Werkzeugen mit Schemas ist wenige KB groß.
    internal const long MaxInfoBytes = 1_000_000;

    // Was ein Modul antwortet, kann beliebig lang sein und steht hier im Log.
    private static string Short(string? text) => ModulePackage.Printable(text ?? "");

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Alles zu einem Modul. Änderungen nur in der Sperre auf diesem Objekt.</summary>
    private sealed class Slot(string moduleId, ModuleOutput output)
    {
        public string ModuleId => moduleId;

        public ModuleOutput Output => output;

        public RunningModule? Run { get; set; }

        /// <summary>Der laufende Prozess; null auch dann, wenn er abgestürzt ist.</summary>
        public RunningModule? Alive => Run is { Process.Exited.IsCompleted: false } ? Run : null;

        /// <summary>Ein Start, der gerade läuft.</summary>
        public Task<bool>? Start { get; set; }

        /// <summary>Das letzte Ende, vielleicht noch nicht fertig.</summary>
        public Task Stop { get; set; } = Task.CompletedTask;

        public int Failures { get; set; }
        public DateTimeOffset NextAttempt { get; set; }
        public string? Error { get; set; }
    }
}
