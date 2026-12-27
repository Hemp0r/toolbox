using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Packages;

/// <summary>
/// Spielt nach dem Start ein, was ein neues Image an Paketen mitbringt: höhere Versionen und dieselben mit neuem Inhalt, denn
/// das Image wird jede Woche mit aktuellen Bibliotheken gebaut. Im Hintergrund, bis dahin antwortet das alte Paket.
/// </summary>
public sealed class ImageUpdates(
    PackageStore store, ModuleCatalog catalog, ModuleInstaller installer, ILogger<ImageUpdates> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
        try
        {
            await store.LoadImageAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            if (!stoppingToken.IsCancellationRequested)
                logger.LogError(ex, "The packages in the image could not be read");
            return;
        }

        foreach (var package in store.Image)
            try
            {
                if (catalog.Find(package.Manifest.Id)?.Installed is { } installed && ComesByItself(package, installed))
                    await UpdateAsync(package, stoppingToken);
            }
            catch (Exception ex)
            {
                if (stoppingToken.IsCancellationRequested)
                    return;
                logger.LogError(ex, "{File} could not be installed", package.File);
            }
    }

    private static bool ComesByItself(ImagePackage package, InstalledModule installed)
    {
        if (installed is not { Manifest: { } before, State: { Current: { } current } state })
            return false;
        if (!PackageOrigin.Image.MayReplace(current.Origin))
            return false;
        var version = package.Manifest.Version;
        if (version < before.Version
            || version == before.Version && (current.Source != PackageSource.Image || current.Content == package.Content)
            || state.SkippedVersion is { } skipped && version <= Version.Parse(skipped))
            return false;
        // Mehr zu dürfen als bisher, entscheidet der Admin.
        return !package.Manifest.NewRights(before).Any() && !package.Manifest.NewDownloads(before).Any();
    }

    private async Task UpdateAsync(ImagePackage package, CancellationToken ct)
    {
        var prepared = await store.PrepareAsync(package.File, PackageOrigin.Image, NetworkReach.Anywhere, ct);
        Task job;
        while (true)
            try
            {
                job = installer.Update(prepared, JobOwner.Toolbox);
                break;
            }
            catch (RejectedException) when (installer.Job is { Done: false } && !ct.IsCancellationRequested)
            {
                // Ein Admin war schneller.
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            catch
            {
                PackageStore.Discard(prepared);
                throw;
            }

        // Ab hier gehört das Paket dem Auftrag. Beim Beenden bricht ihn der Installer selbst ab; hier auf ihn zu warten hielte
        // genau das auf.
        await job.WaitAsync(ct);
    }
}
