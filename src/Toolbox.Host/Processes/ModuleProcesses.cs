using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Share;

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
public sealed class ModuleProcesses(
    ModuleCatalog catalog, IModuleLauncher launcher, ModuleBackups backups, TimeProvider time, ILogger<ModuleProcesses> logger,
    OperatorSettings? settings = null, ShareSettings? share = null)
    : IHostedService
{
    private const int MaxFailures = 3;

    private static readonly TimeSpan ReadyWithin = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CallerWaits = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KillAfter = TimeSpan.FromSeconds(10);
    // Ab dem Beginn des Beendens. Danach ist ein Prozess, der nicht endet, nicht mehr das Problem dessen, der rechnen will.
    private static readonly TimeSpan AsleepWithin = KillAfter + TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MigrateWithin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FinishWithin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryBroken = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Slot> _slots = new();
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>Löscht einen Ordner einer beendeten Aufgabe. Tests halten es hier auf.</summary>
    public Action<string> DeleteFolder { get; set; } = folder => Directory.Delete(folder, recursive: true);

    // Fehlt nur in Tests, dann gelten die Vorgaben.
    private readonly OperatorSettings _settings = settings ?? new OperatorSettings(new ConfigurationBuilder().Build());

    /// <summary>
    /// Startet das Modul, wenn nötig. Gleichzeitige Aufrufer teilen sich einen Start. Solange jemand das Ergebnis hält,
    /// schläft das Modul nicht ein.
    /// </summary>
    /// <exception cref="RejectedException">
    /// 503: Es startet nicht oder nicht rechtzeitig, oder es wird gerade daran gearbeitet. 404: Es ist weg oder abgeschaltet.
    /// </exception>
    public async Task<ModuleLease> AcquireAsync(string moduleId, CancellationToken ct)
    {
        if (catalog.Find(moduleId) is null)
            throw ModuleErrors.Missing();
        var slot = SlotOf(moduleId);
        using var patience = new CancellationTokenSource(CallerWaits, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(patience.Token, _shutdown.Token, ct);
        while (true)
        {
            InstalledModule module;
            Task? held;
            Task<StartResult>? start = null;
            lock (slot)
            {
                // Bei jedem Durchlauf neu: Solange jemand wartet, kann eine andere Version kommen oder das Modul verschwinden.
                if (!slot.Enabled || catalog.Find(moduleId) is not { IsActive: true, Installed: { Manifest.Run: not null } current })
                    throw ModuleErrors.Missing();
                module = current;
                if (_shutdown.IsCancellationRequested)
                    throw ModuleErrors.NotStarting(module);
                held = slot.Hold?.Task;
                if (held is null)
                {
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
                    start = slot.Start ??= BeginStart(slot, module);
                }
            }

            try
            {
                if (held is not null)
                    await held.WaitAsync(either.Token);
                else if (await start!.WaitAsync(either.Token) == StartResult.Failed)
                    throw ModuleErrors.NotStarting(module);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw held is null ? ModuleErrors.StillStarting(module) : ModuleErrors.Updating(module.Name);
            }
        }
    }

    /// <summary>Schaltet das Modul ab oder wieder an. Abgeschaltet endet es, auch mitten in einer Anfrage, und niemand weckt es.</summary>
    public void SetEnabled(string moduleId, bool enabled)
    {
        var slot = SlotOf(moduleId);
        CancellationTokenSource? starting;
        RunningModule? run;
        lock (slot)
        {
            slot.Enabled = enabled;
            if (enabled)
                return;
            starting = slot.CancelStart;
            run = slot.Run;
            if (run is not null)
                BeginStop(slot, run);
        }
        _ = starting?.CancelAsync();
        _ = run?.RefuseAsync(ModuleErrors.Missing());
    }

    /// <summary>
    /// Hält das Modul an, um daran zu arbeiten. Neue Anfragen warten ab sofort. Laufende haben 30 Sekunden, dann bricht der Kern
    /// sie ab. Danach läuft kein Prozess mehr. Ein zweiter Aufrufer wartet auf den ersten.
    /// </summary>
    /// <param name="moduleId">Muss noch nicht installiert sein.</param>
    public async Task<ModuleHold> HoldAsync(string moduleId, CancellationToken ct)
    {
        var slot = SlotOf(moduleId);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        while (true)
        {
            Task other;
            lock (slot)
            {
                _shutdown.Token.ThrowIfCancellationRequested();
                if (slot.Hold is null)
                {
                    slot.Hold = hold;
                    break;
                }
                other = slot.Hold.Task;
            }
            await other.WaitAsync(ct);
        }

        try
        {
            await ClearAsync(slot, ct);
            return new ModuleHold(
                (module, token) => WorkAsync(slot, token, async either =>
                {
                    Prepare(module);
                    await EnsureDataAsync(slot, module, either);
                    return true;
                }),
                (module, token) => WorkAsync(slot, token, async either =>
                {
                    Prepare(module);
                    var (run, info) = await LaunchAsync(slot, module, either);
                    using (run)
                    {
                        try
                        {
                            return new ModuleTrial(info, await ApiDescription.FetchAsync(run.Http, module, time, logger, either));
                        }
                        finally
                        {
                            await EndAsync(run.Process);
                        }
                    }
                }),
                () => EndHold(slot, hold));
        }
        catch
        {
            EndHold(slot, hold);
            throw;
        }
    }

    /// <summary>Beendet, was gerade startet oder läuft. Es kommt nichts nach, denn das Modul ist schon angehalten.</summary>
    private async Task ClearAsync(Slot slot, CancellationToken ct)
    {
        Task? start;
        CancellationTokenSource? cancel;
        lock (slot)
            (start, cancel) = (slot.Start, slot.CancelStart);
        if (start is not null)
        {
            await cancel!.CancelAsync();
            await start;
        }

        RunningModule? run;
        Task? unused = null;
        lock (slot)
        {
            run = slot.Run;
            if (run is { Users: > 0 })
                unused = (run.Unused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        if (unused is not null)
            try
            {
                await Task.WhenAny(unused, run!.Process.Exited).WaitAsync(FinishWithin, time, ct);
            }
            catch (TimeoutException)
            {
                await run!.RefuseAsync(ModuleErrors.Updating(catalog.Find(slot.ModuleId)?.Installed?.Name ?? Text.Verbatim(slot.ModuleId)));
            }

        Task stop;
        lock (slot)
            // Inzwischen kann es auch abgeschaltet oder eingeschlafen sein.
            stop = slot.Run is { } still ? BeginStop(slot, still) : slot.Stop;
        await stop;
    }

    private static void EndHold(Slot slot, TaskCompletionSource hold)
    {
        lock (slot)
        {
            if (slot.Hold != hold)
                return;
            slot.Hold = null;
            // Es kann jetzt eine andere Version sein. Was mit der alten war, zählt nicht mehr.
            slot.Failures = 0;
            slot.Error = null;
        }
        hold.SetResult();
    }

    /// <summary>Arbeit an einem angehaltenen Modul. Das Ende der Toolbox bricht sie ab und wartet auf sie.</summary>
    private async Task<T> WorkAsync<T>(Slot slot, CancellationToken ct, Func<CancellationToken, Task<T>> work)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, ct);
        var task = work(either.Token);
        lock (slot)
            slot.Work = task;
        return await task;
    }

    /// <summary>Beendet das Modul, auch wenn es gerade etwas tut. Danach ist der Prozess weg.</summary>
    public async Task StopAsync(string moduleId, CancellationToken ct)
    {
        if (!_slots.TryGetValue(moduleId, out var slot))
            return;
        Task? pending;
        Task work;
        lock (slot)
            (pending, work) = (slot.Start, slot.Work);
        if (pending is not null)
            await pending.WaitAsync(ct);
        // Woran es scheitert, erfährt der, der daran arbeitet.
        await work.WaitAsync(ct).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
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

    /// <summary>
    /// Beendet alle Module, die gerade nichts tun, und wartet, bis ihr Speicher frei ist. Eine Anfrage, die dabei eintrifft,
    /// startet ihr Modul neu. Jedes hat dafür 15 Sekunden, seit es enden soll: Wer hier wartet, hält alle anderen auf.
    /// </summary>
    /// <param name="except">Dieses Modul bleibt wach.</param>
    public async Task SleepIdleAsync(string? except, CancellationToken ct)
    {
        var stops = new List<Task<string?>>();
        foreach (var slot in _slots.Values.Where(slot => slot.ModuleId != except))
            lock (slot)
            {
                // Wer angehalten ist, um den kümmert sich schon jemand.
                if (slot.Alive is { Users: 0 } run && slot.Hold is null)
                    BeginStop(slot, run);
                // Auch ein Ende, das schon vorher begann.
                stops.Add(EndsInTimeAsync(slot.ModuleId, slot.Stop, AsleepWithin - time.GetElapsedTime(slot.StopBegan)));
            }
        var hanging = (await Task.WhenAll(stops)).OfType<string>().ToArray();
        if (hanging.Length > 0)
            logger.LogWarning(
                "Modules {ModuleIds} do not end, a heavy task starts anyway and may run out of memory", string.Join(", ", hanging));

        // Die ID, wenn es nicht rechtzeitig endet.
        async Task<string?> EndsInTimeAsync(string moduleId, Task stop, TimeSpan left)
        {
            try
            {
                await stop.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, time, ct);
                return null;
            }
            catch (TimeoutException)
            {
                return moduleId;
            }
        }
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
    public Text? ErrorOf(string moduleId)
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
            if (--run.Users > 0)
                return;
            run.Unused?.TrySetResult();
            if (slot.Run == run)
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
        slot.StopBegan = time.GetTimestamp();
        return slot.Stop = Task.Run(async () =>
        {
            // Ein Fehler darf hier nicht hinaus: Auf dieses Ende wartet jeder weitere Start.
            try
            {
                if (!run.Process.Exited.IsCompleted)
                    await EndAsync(run.Process);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Module {ModuleId} could not be stopped cleanly", slot.ModuleId);
                await run.Process.Exited;
            }
            finally
            {
                await run.CleanedUp;
                run.Dispose();
            }
        });
    }

    /// <summary>Räumt nach dem Ende weg, was eine schwere Aufgabe liegen ließ. Wirft nie.</summary>
    private async Task CleanUpAsync(RunningModule run)
    {
        try
        {
            // Mit dem Modul enden auch seine Kindprozesse, es schreibt also niemand mehr.
            await run.Process.Exited;
            var temp = run.Module.TempFolder;
            if (!Directory.Exists(temp))
                return;
            // Folgt keinen Verknüpfungen, sondern entfernt sie nur.
            foreach (var folder in Directory.GetDirectories(temp, HeavyProcess.FolderPrefix + '*'))
                DeleteFolder(folder);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Temporary files of module {ModuleId} could not be deleted", run.Module.Id);
        }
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

    /// <summary>Nur innerhalb der Sperre. Der Start gehört keinem Aufrufer und überlebt, wenn der erste geht.</summary>
    private Task<StartResult> BeginStart(Slot slot, InstalledModule module)
    {
        var cancel = slot.CancelStart = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        return Task.Run(() => StartAsync(slot, module, cancel), CancellationToken.None);
    }

    /// <summary>Wirft nie, den Grund hält <see cref="Slot.Error"/> fest.</summary>
    private async Task<StartResult> StartAsync(Slot slot, InstalledModule module, CancellationTokenSource cancel)
    {
        Languages.UseEnglish();
        RunningModule? run = null;
        Text? error = null;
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
                logger.LogWarning("Module {ModuleId} had ended, code {ExitCode}", module.Id, await crashed.Process.Exited);
                await crashed.CleanedUp;
                crashed.Dispose();
            }
            cancel.Token.ThrowIfCancellationRequested();

            Prepare(module);
            await EnsureSavedDataAsync(slot, module, cancel.Token);
            (run, _) = await LaunchAsync(slot, module, cancel.Token);
            run.CleanedUp = CleanUpAsync(run);
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // Abgeschaltet, angehalten oder die Toolbox endet. Das ist kein Fehler des Moduls.
        }
        catch (Exception ex)
        {
            error = ex is ModuleStartException ? Text.From(ex) : T($"Unexpected error while starting: {ex.Message}");
            logger.LogError(ex, "Module {ModuleId} does not start: {Error}", module.Id, error);
        }

        lock (slot)
        {
            slot.Start = null;
            slot.CancelStart = null;
            slot.Run = run;
            if (cancel.IsCancellationRequested || !slot.Enabled || slot.Hold is not null)
            {
                // Vielleicht lief es gerade eben schon.
                if (run is not null)
                    BeginStop(slot, run);
                return StartResult.Cancelled;
            }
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
            logger.LogInformation("Module {ModuleId} {Version} is running", module.Id, module.Manifest!.Version);
        return run is null ? StartResult.Failed : StartResult.Running;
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
                T($"The path \"{module.Socket}\" is too long for a socket. Set a shorter folder with Modules__TempDirectory."));
    }

    /// <summary>
    /// Beim Start sind die Daten nur dann älter als das Modul, wenn jemand eine Sicherung zurückgespielt hat. Auch die soll eine
    /// misslungene Migration nicht zerstören. Bei einem Update sichert der Installer.
    /// </summary>
    private async Task EnsureSavedDataAsync(Slot slot, InstalledModule module, CancellationToken ct)
    {
        var older = module.Manifest!.DataVersion is { } expected && ModuleData.ReadVersion(module) < expected;
        var backup = older ? await backups.CreateAsync(module, ModuleBackups.PreMigration, ct) : null;
        try
        {
            await EnsureDataAsync(slot, module, ct);
        }
        catch when (backup is not null)
        {
            await backups.RestoreAsync(module, backup, CancellationToken.None);
            throw;
        }
    }

    private async Task EnsureDataAsync(Slot slot, InstalledModule module, CancellationToken ct)
    {
        if (module.Manifest!.DataVersion is not { } expected)
            return;
        if ((ModuleData.ReadVersion(module) ?? 0) < expected)
            await MigrateAsync(slot, module, ct);

        var version = ModuleData.ReadVersion(module)
            ?? throw new ModuleStartException(T($"The module did not set up {ModuleProtocol.DatabaseFile}."));
        if (version != expected)
            throw new ModuleStartException(T($"The data is at level {version}, the module expects {expected}."));
    }

    private async Task MigrateAsync(Slot slot, InstalledModule module, CancellationToken ct)
    {
        var process = Launch(slot, module, ModuleProtocol.ModeMigrate, NewSecret());
        try
        {
            var code = await process.Exited.WaitAsync(MigrateWithin, time, ct);
            if (code != 0)
                throw new ModuleStartException(T($"The data could not be set up, the module ended with code {code}."));
        }
        catch (TimeoutException ex)
        {
            throw new ModuleStartException(T($"Setting up the data took longer than 10 minutes."), ex);
        }
        finally
        {
            if (!process.Exited.IsCompleted)
                await KillAsync(process);
        }
    }

    private async Task<(RunningModule Run, ModuleInfo Info)> LaunchAsync(Slot slot, InstalledModule module, CancellationToken ct)
    {
        var secret = NewSecret();
        var process = Launch(slot, module, ModuleProtocol.ModeServe, secret);
        var run = new RunningModule(process, module, secret);
        try
        {
            return (run, await WaitUntilReadyAsync(run, module, ct));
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
        // Beim Start der Toolbox und vor jedem Auftrag schon geprüft. Eine appsettings.json kann sich aber auch danach noch ändern.
        var (values, error) = _settings.For(module.Manifest!);
        if (error is not null)
            throw new ModuleStartException(error);
        try
        {
            return launcher.Start(new ModuleLaunch(module, mode, secret)
            {
                Settings = values, PublicUrl = module.Manifest!.IsPublic ? share?.Address : null,
            }, slot.Output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new ModuleStartException(T($"The process could not be started: {ex.Message}"), ex);
        }
    }

    private async Task<ModuleInfo> WaitUntilReadyAsync(RunningModule run, InstalledModule module, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(ReadyWithin, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
        while (true)
        {
            if (run.Process.Exited.IsCompleted)
                throw new ModuleStartException(
                    T($"The module ended while starting, code {await run.Process.Exited}."));
            try
            {
                if (await ReadInfoAsync(run, either.Token) is { } info)
                {
                    if (info.Id != module.Id || info.Version != module.Manifest!.Version.ToString())
                        throw new ModuleStartException(
                            T($"The module reports itself as \"{Short(info.Id)}\" {Short(info.Version)}, but \"{module.Id}\" {module.Manifest!.Version} is installed."));
                    return info;
                }
                // Echte Zeit, auch wenn Tests die Uhr stellen: Hier wird nur gewartet, bis der Prozess so weit ist.
                await Task.Delay(TimeSpan.FromMilliseconds(25), either.Token);
            }
            catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
            {
                throw new ModuleStartException(T($"The module was not ready after 20 seconds."), ex);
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
                throw new ModuleStartException(T($"The module answers {ModuleProtocol.InfoPath} with {(int)response.StatusCode}."));
            await response.Content.LoadIntoBufferAsync(MaxInfoBytes, ct);
            return await response.Content.ReadFromJsonAsync<ModuleInfo>(ct);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            throw new ModuleStartException(T($"The answer to {ModuleProtocol.InfoPath} is invalid."), ex);
        }
    }

    // Eine Liste von Werkzeugen mit Schemas ist wenige KB groß.
    internal const long MaxInfoBytes = 1_000_000;

    // Was ein Modul antwortet, kann beliebig lang sein und steht hier im Log.
    private static string Short(string? text) => ModulePackage.Printable(text ?? "");

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private enum StartResult
    {
        Running,
        Failed,

        /// <summary>Wer wartet, sieht noch einmal nach, wie es weitergeht.</summary>
        Cancelled,
    }

    /// <summary>Alles zu einem Modul. Änderungen nur in der Sperre auf diesem Objekt.</summary>
    private sealed class Slot(string moduleId, ModuleOutput output)
    {
        public string ModuleId => moduleId;

        public ModuleOutput Output => output;

        public RunningModule? Run { get; set; }

        /// <summary>Der laufende Prozess; null auch dann, wenn er abgestürzt ist.</summary>
        public RunningModule? Alive => Run is { Process.Exited.IsCompleted: false } ? Run : null;

        /// <summary>Ein Start, der gerade läuft.</summary>
        public Task<StartResult>? Start { get; set; }

        public CancellationTokenSource? CancelStart { get; set; }

        public bool Enabled { get; set; } = true;

        /// <summary>Gesetzt, solange jemand an dem Modul arbeitet. Erledigt, wenn es weitergeht.</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Was gerade an dem angehaltenen Modul geschieht.</summary>
        public Task Work { get; set; } = Task.CompletedTask;

        /// <summary>Das letzte Ende, vielleicht noch nicht fertig.</summary>
        public Task Stop { get; set; } = Task.CompletedTask;

        /// <summary>Wann es begann.</summary>
        public long StopBegan { get; set; }

        public int Failures { get; set; }
        public DateTimeOffset NextAttempt { get; set; }
        public Text? Error { get; set; }
    }
}
