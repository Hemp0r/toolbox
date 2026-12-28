using System.Text.Json.Serialization;
using Toolbox.Abstractions;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Packages;

[JsonConverter(typeof(CamelCaseEnum<JobStep>))]
public enum JobStep
{
    Preparing,
    Downloading,
    Waiting,
    BackingUp,
    Migrating,
    Starting,
}

/// <param name="Version">null beim Entfernen.</param>
/// <param name="Error">Warum es nicht ging, für den Admin.</param>
public sealed record InstallJob(string ModuleId, string? Version, JobStep Step, Text? Error, bool Done);

/// <summary>Wer einen Auftrag gab, fürs Log.</summary>
public sealed record JobOwner(string Name, Guid? Id = null)
{
    /// <summary>Der Kern selbst, bei neuen Paketen im Image.</summary>
    public static JobOwner Toolbox { get; } = new("Toolbox");
}

/// <summary>
/// Installiert, aktualisiert und entfernt Module im Betrieb, immer nur eines zugleich. Umgeschaltet wird mit dem Schreiben von
/// state.json. Geht davor etwas schief oder stirbt der Server, gilt der alte Stand, siehe <see cref="InstallRecovery"/>.
/// </summary>
/// <remarks>
/// Jeder Auftrag prüft sofort und wirft dann eine <see cref="RejectedException"/>. Die zurückgegebene Aufgabe wirft nie: Wie es
/// ausging, steht in <see cref="Job"/>.
/// </remarks>
public sealed class ModuleInstaller(
    ModuleStorage storage, ModuleCatalog catalog, ModuleProcesses processes, ModuleIntroducer introducer, ModuleBackups backups,
    PackageDownloads downloads, ReservedIds reserved, OperatorSettings settings, IServiceScopeFactory scopes, ILogger<ModuleInstaller> logger) : IHostedService
{
    private readonly Lock _starting = new();
    private readonly CancellationTokenSource _stopping = new();
    private volatile InstallJob? _job;
    private Task _running = Task.CompletedTask;

    /// <summary>Der laufende oder letzte Auftrag seit dem Start.</summary>
    public InstallJob? Job => _job;

    /// <summary>Für Tests: läuft nach jedem Schritt, nach dem der Server sterben könnte.</summary>
    public Action<string>? AfterStep { get; set; }

    /// <param name="package">Gehört ab jetzt dem Auftrag, außer er wird abgelehnt.</param>
    /// <param name="rules">Gelten, bevor das Modul erreichbar ist.</param>
    /// <param name="takes">Was der Admin dazu gesehen hat, siehe <see cref="FindTaken"/>.</param>
    public Task<InstallJob> Install(PreparedPackage package, ModuleRules rules, JobOwner by, TakenData? takes = null)
        => Begin(package.Manifest.Id, package.Manifest.Version.ToString(), "install", by,
            () =>
            {
                Check(package, installed: false);
                if (FindTaken(package.Manifest.Id, package.Origin) != takes)
                    throw Conflict(T($"Different data is there by now. Take another look at the package."));
            }, ct => SwitchAsync(package.Manifest.Id, package, NextState(package), rules, ct));

    public Task<InstallJob> Update(PreparedPackage package, JobOwner by)
        => Begin(package.Manifest.Id, package.Manifest.Version.ToString(), "update", by,
            () => Check(package, installed: true), ct => SwitchAsync(package.Manifest.Id, package, NextState(package), null, ct));

    /// <summary>Zurück zur vorigen Version. Die jetzige kommt danach nicht von selbst wieder.</summary>
    public Task<InstallJob> GoBack(string moduleId, JobOwner by)
    {
        var state = StateOf(moduleId);
        return Begin(moduleId, state?.Previous?.Version, "go back", by, () => CheckGoingBack(moduleId, state), ct => SwitchAsync(
            moduleId, null, new PackageState(state!.Previous, null, state.Current!.Version, false, null), null, ct));
    }

    /// <param name="deleteData">Auch Daten, Sicherungen und Rechte.</param>
    public Task<InstallJob> Remove(string moduleId, bool deleteData, JobOwner by)
        => Begin(moduleId, null, deleteData ? "remove with all data" : "remove", by, () =>
        {
            if (catalog.Find(moduleId) is not { Installed: not null })
                throw NotInstalled(moduleId, StatusCodes.Status404NotFound);
        }, ct => RemoveAsync(moduleId, deleteData, ct));

    /// <summary>Löscht, was von einem entfernten Modul noch da ist.</summary>
    public Task<InstallJob> DeleteData(string moduleId, JobOwner by)
        => Begin(moduleId, null, "delete data", by, () =>
        {
            if (catalog.Find(moduleId) is { Installed: { } installed })
                throw Conflict(T($"“{installed.Name}” is still installed. Remove it first."));
            if (!HasLeftovers(moduleId))
                throw new RejectedException(T($"Nothing is left of “{moduleId}”."), StatusCodes.Status404NotFound);
        }, ct => RemoveAsync(moduleId, deleteData: true, ct));

    /// <summary>Ob das Modul entfernt ist, aber noch Daten oder Sicherungen da sind.</summary>
    public bool HasLeftovers(string moduleId)
    {
        try
        {
            return StateOf(moduleId) is { Removed: true }
                && (Directory.Exists(Path.Combine(storage.FolderOf(moduleId), "data")) || backups.SizeOf(moduleId) > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <returns>Daten von jemand anderem, die ein neues Modul dieser Herkunft bekäme; null, wenn es keine gibt.</returns>
    public TakenData? FindTaken(string moduleId, PackageOrigin origin)
        => HasLeftovers(moduleId) && StateOf(moduleId) is { } state && state.RemovedFrom?.IsSameAs(origin) != true
            ? new TakenData(state.RemovedFrom) : null;

    /// <exception cref="RejectedException">Gerade läuft ein anderer Auftrag.</exception>
    public void RefuseIfBusy()
    {
        if (_job is { Done: false } other)
            throw Conflict(T($"There is already a job running for “{other.ModuleId}”. Wait until it is done."));
    }

    /// <param name="installed">null: Unter dieser ID ist nichts installiert.</param>
    /// <returns>Warum ein Paket dieser Herkunft hier nicht hingehört; null, wenn nichts dagegen spricht.</returns>
    public Text? FindRefusal(string moduleId, PackageOrigin origin, PackageOrigin? installed)
        => origin.Source == PackageSource.Community && installed?.IsSameAs(origin) != true && reserved.Contains(moduleId)
            ? T($"The ID “{moduleId}” belongs to Toolbox.")
            : installed is not null && !origin.MayReplace(installed)
                ? T($"Already installed from another source. Remove the module first.") : null;

    /// <returns>Warum sich dieses Paket jetzt nicht installieren oder einspielen ließe; null, wenn nichts dagegen spricht.</returns>
    public Text? FindRefusal(ModuleManifest manifest, PackageOrigin origin, string content)
    {
        try
        {
            Check(new PreparedPackage("", manifest, origin, content, NetworkReach.Internet), catalog.Find(manifest.Id)?.Installed is not null);
            return null;
        }
        catch (RejectedException ex)
        {
            return ex.Explanation;
        }
    }

    /// <returns>Die Version, zu der es zurückgeht; null, wenn es keine gibt oder sich die Daten seitdem geändert haben.</returns>
    public string? FindPrevious(InstalledModule module)
    {
        try
        {
            CheckGoingBack(module.Id, module.State);
            return module.State!.Previous!.Version;
        }
        catch (RejectedException)
        {
            return null;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Bricht den Auftrag ab und wartet, bis der alte Stand wieder da ist.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task running;
        lock (_starting)
        {
            _stopping.Cancel();
            running = _running;
        }
        await running.WaitAsync(cancellationToken);
    }

    private Task<InstallJob> Begin(
        string id, string? version, string action, JobOwner by, Action check, Func<CancellationToken, Task> work)
    {
        lock (_starting)
        {
            if (_stopping.IsCancellationRequested)
                throw new RejectedException(T($"Toolbox is shutting down."), StatusCodes.Status503ServiceUnavailable);
            RefuseIfBusy();
            check();
            _job = new InstallJob(id, version, JobStep.Preparing, null, false);
            logger.LogInformation("Module {ModuleId} {Version} {Action}, by {UserName} ({UserId})", id, version, action, by.Name, by.Id);
            var running = Task.Run(() => RunAsync(id, version, action, work), CancellationToken.None);
            _running = running;
            return running;
        }
    }

    private async Task<InstallJob> RunAsync(string id, string? version, string action, Func<CancellationToken, Task> work)
    {
        Languages.UseEnglish();
        Text? error = null;
        try
        {
            await work(_stopping.Token);
            logger.LogInformation("Module {ModuleId} {Version} {Action}: done", id, version, action);
        }
        catch (Exception ex)
        {
            error = ex switch
            {
                _ when _stopping.IsCancellationRequested => T($"Toolbox was stopped in the meantime."),
                PackageException or ModuleStartException or RejectedException => Text.From(ex),
                IOException or UnauthorizedAccessException => T($"The files could not be written: {ex.Message}"),
                _ => T($"Unexpected error: {ex.Message}"),
            };
            logger.LogError(ex, "Module {ModuleId} {Version} {Action}: failed", id, version, action);
        }
        return _job = _job! with { Error = error, Done = true };
    }

    private void Step(JobStep step) => _job = _job! with { Step = step };

    private PackageState? StateOf(string id)
    {
        try
        {
            return ModuleCatalog.IsValidId(id) ? PackageState.Read(storage.FolderOf(id)) : null;
        }
        catch (PackageException)
        {
            return null;
        }
    }

    /// <summary>Was nach dem Umschalten in state.json steht.</summary>
    private PackageState NextState(PreparedPackage package)
    {
        var before = PackageState.Read(storage.FolderOf(package.Manifest.Id));
        // Dieselbe Version aus einem neuen Image ist kein Schritt, zu dem jemand zurückwill.
        var previous = before?.Current is { } current && current.Version != package.Version.Version ? current : before?.Previous;
        // Die übersprungene bleibt es, bis eine neuere kommt.
        var skipped = before?.SkippedVersion is { } version && Version.Parse(version) > package.Manifest.Version ? version : null;
        return new PackageState(package.Version, previous, skipped, false, null);
    }

    private void Check(PreparedPackage package, bool installed)
    {
        var manifest = package.Manifest;
        var id = manifest.Id;
        var version = package.Version;
        var entry = catalog.Find(id);
        if (entry is { Installed: null, Missing: false })
            throw Conflict(T($"A module with the ID “{id}” is already part of Toolbox."));
        if (installed && entry?.Installed is null)
            throw NotInstalled(id, StatusCodes.Status409Conflict);
        if (!installed && entry?.Installed is not null)
            throw Conflict(T($"“{entry.Installed.Name}” is already installed."));

        var folder = storage.FolderOf(id);
        PackageState? state;
        try
        {
            state = PackageState.Read(folder);
        }
        catch (PackageException ex)
        {
            throw Conflict(T($"{ex.Explanation} Remove the module first, its data will be kept."));
        }
        if (state is null && Directory.Exists(folder) && !InstallRecovery.IsOnlyPackage(folder))
            throw Conflict(T($"“{folder}” already contains files, but no {PackageState.FileName}. Check what they are."));
        if (state?.Pending is not null)
            throw Conflict(T($"An earlier job was interrupted and has not been undone yet. Restart Toolbox."));

        var from = state?.Current?.Origin;
        if (FindRefusal(id, package.Origin, from) is { } refusal)
            throw Conflict(refusal);

        if (state?.Current is { } current)
        {
            if (manifest.Version < Version.Parse(current.Version))
                throw Conflict(T($"{current.Version} is already installed, the package has the older version {version.Version}."));
            if (version.Version == current.Version)
            {
                // Lässt sich das installierte nicht lesen, repariert dasselbe Paket es.
                if (version.Content == current.Content && entry?.Installed?.Manifest is not null)
                    throw Conflict(T($"{current.Version} is already installed."));
                if (version.Content != current.Content
                    && (version.Source, current.Source) is not (PackageSource.Image, PackageSource.Image))
                    throw Conflict(T($"{current.Version} is already installed, but with different content. A change needs a higher version."));
            }
        }

        // Alles, was auch beim nächsten Start gegen das Paket spräche.
        if ((InstalledModules.FindError(storage, manifest, version.Source) ?? settings.For(manifest).Error) is { } error)
            throw Conflict(error);
        if (DataVersionOf(InstalledModules.Describe(storage, id, NextState(package))) is { } data && data > (manifest.DataVersion ?? 0))
            throw Conflict(TooOld(manifest, data));
    }

    private void CheckGoingBack(string id, PackageState? state)
    {
        if (catalog.Find(id) is not { Installed: { } installed })
            throw NotInstalled(id, StatusCodes.Status404NotFound);
        if (state is not { Previous: { } previous, Current: not null, Pending: null })
            throw Conflict(T($"There is no previous version of “{installed.Name}”."));
        var module = InstalledModules.Read(storage, id, state with { Current = previous });
        if ((module.Error ?? settings.For(module.Manifest!).Error) is { } error)
            throw Conflict(error);
        if (installed.Manifest is { } manifest && manifest.DataVersion != module.Manifest!.DataVersion
            || DataVersionOf(module) > (module.Manifest!.DataVersion ?? 0))
            throw Conflict(T($"The data has changed since {previous.Version}. Going back needs a backup, as described in the guide."));
    }

    /// <summary>Nur, um früh abzulehnen: Solange das Modul läuft, ist die Datei vielleicht gesperrt oder der Wert von gestern.</summary>
    private static int? DataVersionOf(InstalledModule module)
    {
        try
        {
            return ModuleData.ReadVersion(module);
        }
        catch (IOException)
        {
            return null;
        }
        catch (ModuleStartException ex)
        {
            throw Conflict(ex.Explanation);
        }
    }

    /// <summary>Bringt das Modul auf <paramref name="next"/>. Bis dahin läuft das alte, bei einem Fehler auch danach.</summary>
    /// <param name="package">null, wenn das Paket schon beim Modul liegt.</param>
    private async Task SwitchAsync(
        string id, PreparedPackage? package, PackageState next, ModuleRules? rules, CancellationToken ct)
    {
        var folder = storage.FolderOf(id);
        var target = Path.Combine(folder, "packages", next.Current!.FolderName);
        var switched = false;
        try
        {
            if (package is not null)
            {
                await DownloadAsync(package, ct);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // Ein Rest, oder das Paket, das hier repariert wird.
                InstallRecovery.DeleteFolder(target);
                Directory.Move(package.Folder, target);
                AfterStep?.Invoke("package");
            }
            var module = InstalledModules.Read(storage, id, next);
            if (module.Error is { } error)
                throw new PackageException(error);

            // Falls der Server beim letzten Mal starb, bevor er es tat: Sonst lebte eine alte Zuordnung wieder auf.
            if (catalog.Find(id) is { Installed.Manifest: { } before })
                await KeepRolesAsync(id, before, ct);

            Step(JobStep.Waiting);
            await using var hold = await processes.HoldAsync(id, ct);
            ModuleInfo? info;
            try
            {
                info = await TryAsync(hold, module, next.Current, ct);
                if (rules is not null)
                    await WithAdministrationAsync(administration => administration.SaveQuietlyAsync(id, rules, ct));
                next.Write(folder);
                switched = true;
            }
            catch
            {
                await UndoAsync(id);
                throw;
            }
            AfterStep?.Invoke("switched");

            if (rules is not null)
                processes.SetEnabled(id, rules.Enabled);
            introducer.Show(module, info);
            // Fehlt danach noch etwas, ist das Update trotzdem geschehen.
            try
            {
                await KeepRolesAsync(id, module.Manifest!, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Removed roles of module {ModuleId} are still assigned", id);
            }
        }
        finally
        {
            Tidy(id, package, switched);
        }
        AfterStep?.Invoke("done");
    }

    /// <summary>Lädt nach, solange die alte Version noch läuft.</summary>
    private async Task DownloadAsync(PreparedPackage package, CancellationToken ct)
    {
        if (package.Manifest.Downloads.Count == 0)
            return;
        Step(JobStep.Downloading);
        var files = new DirectoryInfo(package.Folder).GetFiles("*", SearchOption.AllDirectories);
        var limits = new PackageLimits();
        await downloads.AddAsync(
            package.Folder, package.Manifest.Downloads, InstalledModules.Arch,
            limits with { UnpackedBytes = limits.UnpackedBytes - files.Sum(file => file.Length), Files = limits.Files - files.Length },
            // Nicht aus einem beschädigten Paket.
            catalog.Find(package.Manifest.Id) is { Installed: { Manifest: not null } installed } ? installed.PackageFolder : null, package.Reach, ct);
    }

    /// <summary>Bringt die Daten auf den neuen Stand und startet das Modul zur Probe.</summary>
    /// <returns>Was es über sich sagt; null, wenn es keinen Prozess hat.</returns>
    private async Task<ModuleInfo?> TryAsync(ModuleHold hold, InstalledModule module, InstalledVersion to, CancellationToken ct)
    {
        Step(JobStep.BackingUp);
        var (data, backup) = await SaveDataAsync(module, ct);
        var before = PackageState.Read(module.Folder) ?? new PackageState(null, null, null, false, null);
        (before with { Pending = new PendingChange(to, data, backup) }).Write(module.Folder);
        AfterStep?.Invoke("pending");
        if (module.Manifest!.Run is null)
            return null;

        Step(JobStep.Migrating);
        await hold.PrepareDataAsync(module, ct);
        AfterStep?.Invoke("migrated");

        Step(JobStep.Starting);
        var (info, api) = await hold.TryAsync(module, ct);
        if (introducer.FindError(module, info) is { } error)
            throw new ModuleStartException(error);
        await ModuleCalls.WriteDescriptionAsync(module, info, api, ct);
        AfterStep?.Invoke("tried");
        return info;
    }

    private async Task<(DataBefore Data, string? Backup)> SaveDataAsync(InstalledModule module, CancellationToken ct)
    {
        if (!Directory.Exists(module.DataFolder) || !Directory.EnumerateFileSystemEntries(module.DataFolder).Any())
            return (DataBefore.None, null);
        var version = ModuleData.ReadVersion(module) ?? 0;
        var expected = module.Manifest!.DataVersion;
        if (version > (expected ?? 0))
            throw new ModuleStartException(TooOld(module.Manifest, version));
        if (expected is null || version == expected)
            return (DataBefore.Unchanged, null);
        return await backups.CreateAsync(module, ModuleBackups.PreMigration, ct) is { } name
            ? (DataBefore.Backup, name) : (DataBefore.Unchanged, null);
    }

    /// <summary>Stellt den alten Stand wieder her. Geht das nicht, läuft das Modul nicht mehr: Seine Daten sind vielleicht halb.</summary>
    private async Task UndoAsync(string id)
    {
        var folder = storage.FolderOf(id);
        try
        {
            if (PackageState.Read(folder) is { Pending: not null } state)
                await InstallRecovery.UndoAsync(folder, state, backups);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The previous state of module {ModuleId} could not be restored", id);
            introducer.Show(InstalledModules.Read(storage, id), null);
        }
    }

    /// <summary>Löscht, was nicht mehr gebraucht wird. Bleibt etwas liegen, räumt der nächste Start es weg.</summary>
    private void Tidy(string id, PreparedPackage? package, bool switched)
    {
        var folder = storage.FolderOf(id);
        try
        {
            if (!switched && package is not null)
                PackageStore.Discard(package);
            if (!Directory.Exists(folder))
                return;
            if (PackageState.Read(folder) is { } state)
                InstallRecovery.Tidy(folder, state);
            else if (InstallRecovery.IsOnlyPackage(folder))
                InstallRecovery.DeleteFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PackageException)
        {
            logger.LogWarning(ex, "Leftovers of module {ModuleId} could not be deleted", id);
        }
    }

    private async Task RemoveAsync(string id, bool deleteData, CancellationToken ct)
    {
        var folder = storage.FolderOf(id);
        Step(JobStep.Waiting);
        await using var hold = await processes.HoldAsync(id, ct);
        if (!deleteData && StateOf(id) is { Pending: not null } unfinished)
        {
            await UndoBeforeRemovalAsync(folder, unfinished);
            if (!Directory.Exists(folder))
            {
                introducer.Hide(id);
                return;
            }
        }
        // Ab hier gilt es als entfernt, auch wenn der Server gleich stirbt.
        var before = StateOf(id);
        var removed = new PackageState(
            null, null, null, true, null, deleteData ? null : before?.Current?.Origin ?? before?.RemovedFrom);
        removed.Write(folder);
        introducer.Hide(id);
        AfterStep?.Invoke("removed");
        InstallRecovery.DeleteFolder(Path.Combine(storage.TempRoot, id));
        InstallRecovery.Tidy(folder, removed);
        if (!deleteData)
            return;

        await WithAdministrationAsync(administration => administration.ForgetAsync(id, ct));
        backups.DeleteAll(id);
        // Zuletzt und in einem Schritt: Bis dahin lässt es sich wiederholen, danach sind keine halben Daten da.
        // state.json bleibt, sonst käme ein Modul aus dem Image beim nächsten Start von selbst wieder.
        var data = Path.Combine(folder, "data");
        if (!Directory.Exists(data))
            return;
        var trash = storage.NewStagingPath();
        Directory.Move(data, trash);
        InstallRecovery.DeleteFolder(trash);
    }

    /// <summary>Danach weiß niemand mehr, dass die Daten halb umgestellt sind. Eine spätere Installation nähme sie, wie sie sind.</summary>
    private async Task UndoBeforeRemovalAsync(string folder, PackageState state)
    {
        try
        {
            await InstallRecovery.UndoAsync(folder, state, backups);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleStartException)
        {
            throw new ModuleStartException(
                T($"The data is unusable after an interrupted change, and the backup {state.Pending!.Backup} could not be restored: {Text.From(ex)} Fix this, or remove the module with all data."));
        }
    }

    private Task KeepRolesAsync(string id, ModuleManifest manifest, CancellationToken ct)
        => WithAdministrationAsync(administration => administration.KeepRolesAsync(id, [.. manifest.Roles.Select(role => role.Id)], ct));

    private async Task WithAdministrationAsync(Func<ModuleAdministration, Task> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ModuleAdministration>());
    }

    private static Text TooOld(ModuleManifest manifest, int data)
        => T($"The data is already at level {data}, the package {manifest.Version} only knows level {manifest.DataVersion ?? 0}.");

    private static RejectedException Conflict(Text message) => new(message, StatusCodes.Status409Conflict);

    private static RejectedException NotInstalled(string id, int status) => new(T($"The module “{id}” is not installed."), status);
}
