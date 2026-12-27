using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Client;

internal sealed record UpdateSnippetRequest(string? Title, bool? Pinned);

internal sealed record CreateFileRequest(string Name, long Size);

internal sealed record CreateTokenRequest(string Name, string[] Modules, int ExpiresInDays, TokenAccess Access);

internal sealed record ConnectRequest(string Challenge, string Name);

internal sealed record RedeemCodeRequest(string Code, string Verifier);

internal sealed record CompleteSetupRequest(IReadOnlyDictionary<string, ModuleRules> Modules);

internal sealed record CreatePackageUploadRequest(long Size);

internal sealed record InstallModuleRequest(
    string Content, ModuleRules Rules, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Address,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TakenData? TakesOver);

internal sealed record UpdateModuleRequest(
    string Content, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Address);

internal sealed record RemoveModuleRequest(bool DeleteData);

internal sealed record LoadCatalogPackageRequest(
    string Id, string Version, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Address);

internal sealed record SourceRequest(string Address);

/// <param name="Offset">So viel ist schon da.</param>
internal sealed record WrongOffset(long Offset);

/// <summary>Die Felder aus Problem Details, die für Menschen gedacht sind. Der Titel ist immer englisch.</summary>
internal sealed record Problem(string? Detail = null, Dictionary<string, string[]>? Errors = null);

/// <summary>Zur Bauzeit erzeugt, weil Webseite und Desktop-App gekürzt ausgeliefert werden.</summary>
// Fehlende Felder sind ein Fehler: sonst käme fremdes JSON als leere Liste an.
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Me))]
[JsonSerializable(typeof(IReadOnlyList<ModuleInfo>))]
[JsonSerializable(typeof(ModulePage))]
[JsonSerializable(typeof(ModuleOverview))]
[JsonSerializable(typeof(ModuleRules))]
[JsonSerializable(typeof(CompleteSetupRequest))]
[JsonSerializable(typeof(CreatedPackageUpload))]
[JsonSerializable(typeof(PackagePreview))]
[JsonSerializable(typeof(CreatePackageUploadRequest))]
[JsonSerializable(typeof(InstallModuleRequest))]
[JsonSerializable(typeof(UpdateModuleRequest))]
[JsonSerializable(typeof(RemoveModuleRequest))]
[JsonSerializable(typeof(LoadCatalogPackageRequest))]
[JsonSerializable(typeof(SourceRequest))]
[JsonSerializable(typeof(SourceView))]
[JsonSerializable(typeof(WrongOffset))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(Snippet))]
[JsonSerializable(typeof(SnippetPage))]
[JsonSerializable(typeof(StoredFile))]
[JsonSerializable(typeof(StoredFiles))]
[JsonSerializable(typeof(CreateFileRequest))]
[JsonSerializable(typeof(IReadOnlyList<TokenInfo>))]
[JsonSerializable(typeof(CreatedToken))]
[JsonSerializable(typeof(McpInfo))]
[JsonSerializable(typeof(UpdateSnippetRequest))]
[JsonSerializable(typeof(CreateTokenRequest))]
[JsonSerializable(typeof(ConnectRequest))]
[JsonSerializable(typeof(ConnectCode))]
[JsonSerializable(typeof(RedeemCodeRequest))]
[JsonSerializable(typeof(Problem))]
internal sealed partial class ToolboxJsonContext : JsonSerializerContext;
