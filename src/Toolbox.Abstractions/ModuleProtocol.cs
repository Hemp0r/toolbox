using System.Text.Json;

namespace Toolbox.Abstractions;

/// <summary>
/// Was Kern und Modulprozess am Socket miteinander sprechen, für beide Seiten. Beschrieben in docs/modul-vertrag.md und Teil
/// des Vertrags: Ändern geht nur mit einer neuen Hauptversion.
/// </summary>
public static class ModuleProtocol
{
    /// <summary>Alle Kopfzeilen zwischen Kern und Modul beginnen so. Von außen lässt der Kern keine davon durch.</summary>
    public const string HeaderPrefix = "Toolbox-";

    public const string Secret = "Toolbox-Secret";
    public const string User = "Toolbox-User";

    /// <summary>In Prozentschreibweise, denn Kopfzeilen können keine Umlaute.</summary>
    public const string UserName = "Toolbox-User-Name";

    public const string Caller = "Toolbox-Caller";
    public const string CallerSession = "session";
    public const string CallerToken = "token";
    public const string CallerAgent = "agent";

    /// <summary>IDs, mit Komma getrennt.</summary>
    public const string Roles = "Toolbox-Roles";

    /// <summary>Darunter ruft nur der Kern selbst auf, nie ein Nutzer.</summary>
    public const string InternalPath = "/_toolbox";

    public const string InfoPath = "/_toolbox/info";
    public const string ToolsPath = "/_toolbox/tools/";
    public const string CleanupPath = "/_toolbox/cleanup";
    public const string OpenApiPath = "/_toolbox/openapi.json";

    public const string ModeVariable = "TOOLBOX_MODE";
    public const string SocketVariable = "TOOLBOX_SOCKET";
    public const string SecretVariable = "TOOLBOX_SECRET";
    public const string DataVariable = "TOOLBOX_DATA";
    public const string TempVariable = "TOOLBOX_TEMP";
    public const string ModeServe = "serve";
    public const string ModeMigrate = "migrate";

    /// <summary>In TOOLBOX_DATA; "PRAGMA user_version" darin ist die dataVersion.</summary>
    public const string DatabaseFile = "module.db";

    /// <summary>Höchstens so groß ist der Body einer Anfrage.</summary>
    public const long MaxBodyBytes = 30_000_000;
}

/// <summary>Antwort auf <see cref="ModuleProtocol.InfoPath"/>.</summary>
public sealed record ModuleInfo(string Id, string Version, IReadOnlyList<ModuleToolInfo> Tools);

/// <summary>Ein Werkzeug für KI-Agenten, wie <see cref="ModuleTool"/>, aber mit Schema statt Code.</summary>
public sealed record ModuleToolInfo(
    string Name, string Description, bool Writes, bool Destructive, JsonElement InputSchema);
