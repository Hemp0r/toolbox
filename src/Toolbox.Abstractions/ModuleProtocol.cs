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

    /// <summary>Ein Besucher ohne Anmeldung, nur unter <see cref="PublicPath"/>.</summary>
    public const string CallerPublic = "public";

    /// <summary>IDs, mit Komma getrennt.</summary>
    public const string Roles = "Toolbox-Roles";

    /// <summary>Nur bei Routen aus "heavy": So viele Sekunden wartet der Kern noch auf den Anfang der Antwort.</summary>
    public const string Heavy = "Toolbox-Heavy";

    /// <summary>Nur bei öffentlichen Anfragen: IDs aller gesperrten Nutzer, mit Komma getrennt.</summary>
    public const string BlockedUsers = "Toolbox-Blocked-Users";

    /// <summary>Darunter ruft nur der Kern selbst auf, nie ein Nutzer.</summary>
    public const string InternalPath = "/_toolbox";

    /// <summary>Darunter kommen Anfragen von Besuchern ohne Anmeldung an.</summary>
    public const string PublicPath = "/public";

    public const string InfoPath = "/_toolbox/info";
    public const string ToolsPath = "/_toolbox/tools/";
    public const string CleanupPath = "/_toolbox/cleanup";
    public const string OpenApiPath = "/_toolbox/openapi.json";

    public const string ModeVariable = "TOOLBOX_MODE";
    public const string SocketVariable = "TOOLBOX_SOCKET";
    public const string SecretVariable = "TOOLBOX_SECRET";
    public const string DataVariable = "TOOLBOX_DATA";
    public const string TempVariable = "TOOLBOX_TEMP";

    /// <summary>Die Einstellungen aus module.json mit ihrem geltenden Wert, als JSON. Fehlt, wenn es keine gibt.</summary>
    public const string SettingsVariable = "TOOLBOX_SETTINGS";

    /// <summary>Unter welcher Adresse öffentliche Wege erreichbar sind. Fehlt ohne das Recht dazu und ohne Share:Url.</summary>
    public const string PublicUrlVariable = "TOOLBOX_PUBLIC_URL";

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
