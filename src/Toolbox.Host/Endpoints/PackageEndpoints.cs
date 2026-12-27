using Microsoft.AspNetCore.Mvc;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Endpoints;

public sealed record CreateUploadRequest(long? Size);

public sealed record CreatedUpload(Guid Id);

/// <summary>Alles aus der Vorschau, damit nur eingespielt wird, was der Admin gesehen hat.</summary>
public sealed record InstallRequest(string? Content, ModuleRulesRequest? Rules, string? Address = null, TakenData? TakesOver = null);

public sealed record UpdateRequest(string? Content, string? Address = null);

public sealed record RemoveRequest(bool DeleteData);

/// <param name="Address">null: aus dem Katalog der Toolbox.</param>
public sealed record LoadRequest(string? Id, string? Version, string? Address = null);

/// <summary>
/// Pakete hochladen, aus Katalog und Repositories laden, installieren und entfernen, nur für Admins im Browser. Was dauert, läuft als Auftrag weiter, und wie es
/// steht, sagt <c>GET /api/modules/admin</c>: Cloudflare bricht Anfragen nach 100 Sekunden ab.
/// </summary>
public static class PackageEndpoints
{
    public static void MapPackageEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/modules").RequireAuthorization(AuthSetup.AdminPolicy).AnswerRejections();
        admin.MapPost("/uploads", (CreateUploadRequest request, PackageUploads uploads) =>
        {
            var id = uploads.Create(request.Size ?? 0);
            return Results.Created($"/api/modules/uploads/{id}", new CreatedUpload(id));
        });
        admin.MapPut("/uploads/{id:guid}", AppendAsync)
            .WithMetadata(new RequestSizeLimitAttribute(PackageUploads.MaxPartBytes));
        admin.MapPost("/uploads/{id:guid}/check", CheckAsync);
        admin.MapDelete("/uploads/{id:guid}", (Guid id, PackageUploads uploads) =>
        {
            uploads.Delete(id);
            return Results.NoContent();
        });

        admin.MapPost("/catalog/refresh", async (CatalogSources sources, CancellationToken ct) =>
        {
            await sources.RefreshAsync(ct);
            return Results.NoContent();
        });
        admin.MapPost("/catalog/load", (LoadRequest request, CatalogViews views, CatalogPackages packages) =>
        {
            var found = request is { Id: { } id, Version: { } version } ? views.Find(id, version, request.Address) : null;
            var (source, entry) = found ?? throw CatalogPackages.NotOffered();
            packages.Load(source, request.Id!, entry);
            return Results.Accepted();
        });
        admin.MapDelete("/catalog/load", (string id, Version version, string? address, CatalogPackages packages) =>
        {
            packages.Drop(id, version, address);
            return Results.NoContent();
        });

        admin.MapPost("/{id}/install", InstallAsync);
        admin.MapPost("/{id}/update", UpdateAsync);
        admin.MapPost("/{id}/back", (string id, ModuleInstaller installer, ICurrentUser user) =>
        {
            _ = installer.GoBack(id, Owner(user));
            return Results.Accepted();
        });
        admin.MapPost("/{id}/remove", (string id, RemoveRequest request, ModuleInstaller installer, ICurrentUser user) =>
        {
            _ = installer.Remove(id, request.DeleteData, Owner(user));
            return Results.Accepted();
        });
        admin.MapDelete("/{id}/data", async (string id, ModuleInstaller installer, ICurrentUser user) =>
            (await installer.DeleteData(id, Owner(user))).Error is { } error
                ? Results.Problem(detail: error.ToString(), statusCode: StatusCodes.Status500InternalServerError)
                : Results.NoContent());
        admin.MapGet("/{id}/output", (string id, ModuleCatalog catalog, ModuleProcesses processes) =>
            catalog.Find(id) is { Installed: not null } ? Results.Ok(processes.OutputOf(id)) : Results.NotFound());
    }

    private static async Task<IResult> AppendAsync(
        Guid id, long offset, HttpRequest request, PackageUploads uploads, CancellationToken ct)
    {
        if (request.ContentLength > PackageUploads.MaxPartBytes)
            throw new RejectedException(T($"A part can be at most 20 MB."), StatusCodes.Status413PayloadTooLarge);
        try
        {
            await uploads.AppendAsync(id, offset, request.Body, ct);
            return Results.NoContent();
        }
        catch (WrongOffsetException ex)
        {
            return Results.Problem(
                detail: ex.Message, statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["offset"] = ex.Offset });
        }
    }

    private static async Task<IResult> CheckAsync(Guid id, PackageUploads uploads, PackageViews views, CancellationToken ct)
    {
        try
        {
            return Results.Ok(views.Preview(await uploads.CheckAsync(id, ct)));
        }
        catch (PackageException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> InstallAsync(
        string id, InstallRequest request, PackageStore store, PackageUploads uploads, CatalogPackages offers, ModuleInstaller installer,
        ModuleAdministration modules, ICurrentUser user, CancellationToken ct)
    {
        installer.RefuseIfBusy();
        var manifest = (FindImage(store, id, request.Content, request.Address)?.Manifest
            ?? Find(uploads, offers, id, request.Content, request.Address)?.Manifest)
            ?? throw Gone(installer);
        var (rules, error) = await ModuleEndpoints.ReadAsync(
            request.Rules, [.. manifest.Roles.Select(role => role.Id)], modules, ct);
        if (rules is null)
            throw new RejectedException(error!);
        await StartAsync(
            id, request.Content, request.Address, store, uploads, offers, installer,
            package => installer.Install(package, rules, Owner(user), request.TakesOver), ct);
        return Results.Accepted();
    }

    private static async Task<IResult> UpdateAsync(
        string id, UpdateRequest request, PackageStore store, PackageUploads uploads, CatalogPackages offers, ModuleInstaller installer,
        ICurrentUser user, CancellationToken ct)
    {
        installer.RefuseIfBusy();
        await StartAsync(
            id, request.Content, request.Address, store, uploads, offers, installer, package => installer.Update(package, Owner(user)), ct);
        return Results.Accepted();
    }

    /// <summary>Beginnt den Auftrag mit genau dem Paket, das der Admin gesehen hat.</summary>
    private static async Task StartAsync(
        string id, string? content, string? address, PackageStore store, PackageUploads uploads, CatalogPackages offers,
        ModuleInstaller installer, Action<PreparedPackage> start, CancellationToken ct)
    {
        // Zuerst das aus dem Image: Mit gleichem Inhalt ist es dasselbe, und ihm vertraut der Kern.
        if (FindImage(store, id, content, address) is { } image)
        {
            PreparedPackage package;
            try
            {
                package = await store.PrepareAsync(image.File, PackageOrigin.Image, NetworkReach.Anywhere, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw PackageStore.CannotWrite(ex);
            }
            try
            {
                if (package.Content != content)
                    throw Gone(installer);
                start(package);
            }
            catch
            {
                PackageStore.Discard(package);
                throw;
            }
        }
        else if (Find(uploads, offers, id, content, address) is not { } ready || !uploads.TryUse(ready, start) && !offers.TryUse(ready, start))
        {
            throw Gone(installer);
        }
    }

    private static ImagePackage? FindImage(PackageStore store, string id, string? content, string? address)
        => address is not null ? null : store.Image.FirstOrDefault(package => package.Manifest.Id == id && package.Content == content);

    /// <summary>Auch nach der Adresse: Derselbe Inhalt aus zwei Quellen ist nicht dasselbe.</summary>
    private static PreparedPackage? Find(
        PackageUploads uploads, CatalogPackages offers, string id, string? content, string? address)
        => content is null ? null
            : ((PreparedPackage?[])[offers.Find(id, content), uploads.Find(id, content)])
                .FirstOrDefault(package => package is not null && package.Origin.Address == address);

    private static RejectedException Gone(ModuleInstaller installer)
    {
        // Bei einem Doppelklick hat es gerade der erste genommen.
        installer.RefuseIfBusy();
        return new RejectedException(
            T($"This package is no longer available, there may be a different one by now. Take another look at it."),
            StatusCodes.Status409Conflict);
    }

    private static JobOwner Owner(ICurrentUser user) => new(user.Name, user.Id);
}
