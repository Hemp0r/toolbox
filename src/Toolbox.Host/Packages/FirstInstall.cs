using Microsoft.EntityFrameworkCore;
using Toolbox.Host.Data;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Packages;

/// <summary>
/// Installiert beim Start, was im Image liegt und hier noch nie installiert war, für alle Nutzer. Läuft vor der ersten Anfrage;
/// eingerichtet wird das Modul danach im Hintergrund, siehe <see cref="ModuleIntroducer"/>.
/// </summary>
public sealed class FirstInstall(
    PackageStore store, ModuleStorage storage, ModuleCatalog catalog, ModuleIntroducer introducer, IServiceScopeFactory scopes,
    ILogger<FirstInstall> logger)
{
    /// <summary>Für Tests: läuft nach jedem Schritt, nach dem der Server sterben könnte.</summary>
    public Action<string>? AfterStep { get; set; }

    /// <summary>Wirft nie: Ohne ein Modul aus dem Image startet die Toolbox trotzdem, und der nächste Start versucht es wieder.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        foreach (var (file, manifest) in store.ReadManifests())
        {
            PreparedPackage? package = null;
            try
            {
                if (!IsNew(manifest))
                    continue;
                // Zuerst, denn ohne Regel dürfte niemand das Modul benutzen, und nach dem Umschalten holte sie keiner mehr nach.
                await AllowEveryoneAsync(manifest.Id, ct);
                AfterStep?.Invoke("rule");
                package = await store.PrepareAsync(file, PackageSource.Image, ct);
                AfterStep?.Invoke("unpacked");
                Install(package);
                logger.LogInformation("Modul {ModuleId} {Version} aus dem Image installiert", manifest.Id, manifest.Version);
                if (manifest.Run is not null)
                    InstalledModules.WarnIfOpen(storage.Protection, [manifest.Id], logger);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                    return;
                logger.LogError(ex, "Modul {ModuleId} aus dem Image ließ sich nicht installieren. "
                    + "Die Toolbox versucht es beim nächsten Start wieder", manifest.Id);
                Clean(manifest.Id, package);
            }
        }
    }

    private bool IsNew(ModuleManifest manifest)
    {
        if (catalog.Find(manifest.Id) is { Missing: false })
            return false;
        var folder = storage.FolderOf(manifest.Id);
        // Auch wenn darin "entfernt" steht oder sie nicht lesbar ist: Dann entscheidet der Admin.
        if (File.Exists(Path.Combine(folder, PackageState.FileName)))
            return false;
        if (Directory.Exists(folder) && !InstallRecovery.IsOnlyPackage(folder))
        {
            logger.LogWarning("Modul {ModuleId} aus dem Image wird nicht installiert: Unter {Folder} liegen schon Dateien, "
                + "aber keine {File}", manifest.Id, folder, PackageState.FileName);
            return false;
        }
        // Mehr als das Nötigste zu dürfen, bestätigt ein Admin.
        if (manifest.Rights.Count > 0 || manifest.Downloads.Count > 0)
            return false;
        if (InstalledModules.FindError(storage, manifest, PackageSource.Image) is { } error)
        {
            logger.LogWarning("Modul {ModuleId} aus dem Image wird nicht installiert: {Error}", manifest.Id, error);
            return false;
        }
        return true;
    }

    private async Task AllowEveryoneAsync(string id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        // Was ein Admin schon eingestellt hat, gilt weiter.
        if (await db.Modules.AnyAsync(m => m.ModuleId == id, ct))
            return;
        db.Modules.Add(new ModuleSetting { ModuleId = id });
        await db.SaveChangesAsync(ct);
    }

    private void Install(PreparedPackage package)
    {
        var id = package.Manifest.Id;
        var folder = storage.FolderOf(id);
        var target = Path.Combine(folder, "packages", package.Version.FolderName);
        InstallRecovery.DeleteFolder(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(package.Folder, target);
        AfterStep?.Invoke("package");
        new PackageState(package.Version, null, null, false, null).Write(folder);
        AfterStep?.Invoke("state");
        introducer.Show(InstalledModules.Read(storage, id), null);
    }

    private void Clean(string id, PreparedPackage? package)
    {
        try
        {
            if (package is not null)
                PackageStore.Discard(package);
            var folder = storage.FolderOf(id);
            if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, PackageState.FileName))
                && InstallRecovery.IsOnlyPackage(folder))
                InstallRecovery.DeleteFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Reste von Modul {ModuleId} ließen sich nicht löschen", id);
        }
    }
}
