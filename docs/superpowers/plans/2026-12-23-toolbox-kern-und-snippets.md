# Toolbox: Kern und Snippets Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eine selbst gehostete API mit nachladbaren Modulen, Login über Authelia, API-Tokens und dem ersten Modul Snippets.

**Architecture:** Ein ASP.NET-Core-Prozess lädt Module beim Start aus Ordnern, je in einem eigenen `AssemblyLoadContext`. Der Kern stellt Login, Tokens und eine zentrale SQLite-Datei; jedes Modul bringt eigenen `DbContext` und Migrationen mit. Module sehen nur `Toolbox.Abstractions`.

**Tech Stack:** .NET 11, ASP.NET Core Minimal APIs, EF Core 11 + SQLite, OpenIdConnect-Handler, Scalar, xUnit v3, Docker

**Spec:** `docs/superpowers/specs/2026-12-23-toolbox-kern-und-snippets-design.md`

## Global Constraints

- `net11.0`, Nullable aktiv, Warnungen sind Fehler, zentrale Paketversionen in `Directory.Packages.props`.
- Paketversionen: `Microsoft.*` 11.0.1, `Scalar.AspNetCore` 3.6.0, `xunit.v3` 4.0.4.
- Kein Frontend, keine Dateiablage, keine Rollen.
- Modul-ID: `^[a-z][a-z0-9]*$`, gleich dem Ordnernamen. Reserviert: `me`, `modules`, `tokens`.
- Zeiten sind `DateTime` in UTC und kommen aus `TimeProvider`. Kein `DateTimeOffset` in Entitäten, weil SQLite danach nicht sortieren kann.
- IDs sind `Guid.CreateVersion7()`.
- Fehler als Problem Details. Logs enthalten weder Snippet-Inhalte noch Tokens.
- Tests nutzen echtes SQLite in einem temporären Ordner, nie den In-Memory-Provider.
- Commits enden mit `Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`.

## Review Focus

1. Umlaute, Emojis, CRLF und BOM: Der Abruf über `raw` ist bytegleich zum Eingefügten. (Task 5)
2. Viele gleichzeitige Schreibzugriffe: keine Antwort mit "database is locked". (Task 5)
3. Authelia nicht erreichbar: `/login` liefert 503 mit verständlichem Text, bestehende Sitzungen laufen weiter. (Task 3)
4. Gefälschtes `X-Forwarded-For` von einem unbekannten Absender: wird ignoriert, das Rate-Limit ist so nicht umgehbar. (Task 4)
5. `/data` nicht beschreibbar, typisch bei falschen Rechten auf Unraid: Start bricht mit Pfad und Benutzer-ID in der Meldung ab. (Task 2)

## Dateien

```
Toolbox.slnx  global.json  Directory.Build.props  Directory.Packages.props
Dockerfile  .dockerignore  compose.example.yml
docs/authelia.md  docs/modul-schreiben.md
src/Toolbox.Abstractions/   IModule, ICurrentUser, ICleanupTask, ModuleDbContext, ModuleServices
src/Toolbox.Host/
  Program.cs                nur Verdrahtung
  Modules/                  ModuleLoadContext, ModuleCatalog, ModuleMapper
  Data/                     CoreDbContext, Entitäten, Migrations, DatabaseMigrator, Backups
  Auth/                     Sitzung, Tokens, Herkunftsprüfung, Limiter
  Endpoints/                Core- und Token-Routen
  Maintenance/              CleanupService, DailyBackupTask
  Cli/UserCommand.cs
src/Modules/Toolbox.Snippets/
tests/Toolbox.TestModule/   ein Modul, dessen Verhalten vom Ordnernamen abhängt
tests/Toolbox.Tests/
```

---

### Task 1: Projektgerüst, Vertrag und Modul-Lader

**Files:** Gerüstdateien, `src/Toolbox.Abstractions/*`, `src/Toolbox.Host/Modules/{ModuleLoadContext,ModuleCatalog}.cs`, `tests/Toolbox.TestModule/*`, `tests/Toolbox.Tests/ModuleCatalogTests.cs`

**Interfaces – Produces:**

```csharp
// Toolbox.Abstractions
public interface IModule { string Id { get; } void ConfigureServices(IServiceCollection services, IConfiguration config); void MapEndpoints(RouteGroupBuilder group); }
public interface ICurrentUser { Guid Id { get; } string Name { get; } }
public interface ICleanupTask { Task RunAsync(CancellationToken ct); }

// Toolbox.Host
public sealed class ModuleEntry { string Id; IModule? Module; string? Error; bool IsActive; void Fail(string error); }
public sealed class ModuleCatalog {
    IReadOnlyList<ModuleEntry> Entries { get; }
    static ModuleCatalog Load(IReadOnlyList<string> paths, IReadOnlyList<string> enabled, ILogger logger);
    void ConfigureServices(IServiceCollection services, IConfiguration config);
}
```

- [ ] **Step 1: Gerüst anlegen.** `git init`, `.gitignore`, Solution und Projekte. `global.json` legt SDK 11.0.100 mit `rollForward: latestFeature` und den Test-Runner `Microsoft.Testing.Platform` fest. Modulprojekte setzen `EnableDynamicLoading=true` und binden `Toolbox.Abstractions` mit `Private=false`, `ExcludeAssets=runtime` ein. Ein MSBuild-Target kopiert die Ausgabe von `Toolbox.TestModule` und `Toolbox.Snippets` nach `$(OutDir)/module-src/<projekt>/` des Testprojekts.
- [ ] **Step 2: Testmodul schreiben.** `Id` ist der Name des Ordners, in dem die DLL liegt. Verhalten nach ID: `good` bietet `GET /ping` → `"pong"`; `throws` wirft in `ConfigureServices`; `anonymous` nutzt `AllowAnonymous`; `badmigration` kommt in Task 2 dazu.
- [ ] **Step 3: Tests schreiben, die fehlschlagen**

```csharp
Loads_module_from_folder                 // Entries.Single(): Id "good", IsActive
Contract_type_is_shared_with_host        // Module is IModule
Module_assembly_uses_own_load_context    // AssemblyLoadContext.GetLoadContext(asm) != Default
Folder_without_module_is_reported        // IsActive false, Error nicht leer, "good" bleibt aktiv
Failing_ConfigureServices_is_isolated    // "throws" inaktiv; keine seiner Registrierungen landet in services
Enabled_filter_limits_modules            // enabled ["good"] → "throws" fehlt in Entries
Unknown_enabled_id_is_reported           // enabled ["typo"] → Eintrag "typo" mit Error
Duplicate_id_aborts                      // gleicher Ordner in zwei Pfaden → InvalidOperationException, Meldung nennt beide Pfade
Reserved_or_invalid_id_is_reported       // "tokens", "Foo-Bar" → inaktiv
```

- [ ] **Step 4:** `dotnet test` → die neuen Tests schlagen fehl.
- [ ] **Step 5: Implementieren.** Einstiegs-DLL ist die mit der einzigen `*.deps.json` im Ordner. `ModuleLoadContext.Load` gibt für `Toolbox.Abstractions`, `Microsoft.AspNetCore.*`, `Microsoft.Extensions.*`, `Microsoft.EntityFrameworkCore*`, `Microsoft.Data.Sqlite*` und `SQLitePCLRaw*` `null` zurück (kommt vom Kern), sonst entscheidet `AssemblyDependencyResolver`, auch für native Bibliotheken. `ConfigureServices` schreibt je Modul in eine temporäre `ServiceCollection` und übernimmt sie nur bei Erfolg. Fehlende Pfade werden ignoriert.
- [ ] **Step 6:** `dotnet test` → alles grün. Commit `feat: Modulvertrag und Modul-Lader`.

### Task 2: Datenbank, Migrationen, Sicherung, Aufräumen

**Files:** `src/Toolbox.Abstractions/{ModuleDbContext,ModuleServices}.cs`, `src/Toolbox.Host/Data/*`, `src/Toolbox.Host/Maintenance/*`, `tests/Toolbox.Tests/{DatabaseTests,BackupTests}.cs`

**Interfaces – Consumes:** `ModuleCatalog`, `ModuleEntry.Fail`, `ICleanupTask`

**Produces:**

```csharp
// Toolbox.Abstractions
public abstract class ModuleDbContext(DbContextOptions options, string moduleId) : DbContext(options) {
    protected abstract void BuildModel(ModelBuilder model);   // danach setzt die Basis das Präfix "<id>_"
}
public sealed record ToolboxDatabase(string ConnectionString);
public sealed record ModuleDbRegistration(string ModuleId, Type ContextType);
public static IServiceCollection AddModuleDbContext<T>(this IServiceCollection services, string moduleId) where T : ModuleDbContext;

// Toolbox.Host
public class User     { Guid Id; string Issuer; string Subject; string Name; bool Disabled; Guid SessionStamp; DateTime CreatedAt; }
public class ApiToken { Guid Id; Guid UserId; string Name; string Hash; string[] Modules; DateTime CreatedAt; DateTime ExpiresAt; }
public sealed class CoreDbContext : DbContext { DbSet<User> Users; DbSet<ApiToken> Tokens; }   // Präfix "core_"
public sealed class DatabaseMigrator { Task MigrateAsync(CancellationToken ct); }
public sealed class Backups { Task<string> CreateAsync(string prefix, CancellationToken ct); }  // <prefix>-yyyyMMdd-HHmmss.db
```

Eindeutige Indizes: `User(Issuer, Subject)`, `ApiToken(Hash)`. Der Datenordner kommt aus `Data:Directory`, Standard `/data`.

- [ ] **Step 1: Testmodul erweitern:** `good` erhält eine Tabelle `items`; `badmigration` eine Migration mit ungültigem SQL.
- [ ] **Step 2: Tests schreiben, die fehlschlagen**

```csharp
Creates_core_and_module_tables           // "core_users", "good_items", "good___EFMigrationsHistory" vorhanden
Uses_wal                                 // PRAGMA journal_mode → "wal"
Datetimes_come_back_as_utc               // Kind == Utc
Failing_module_migration_disables_module // "badmigration" inaktiv, "good" aktiv
Failing_core_migration_aborts_start
Pending_migration_on_existing_db_creates_backup  // eine "pre-migration-*.db", lesbar
Fresh_db_creates_no_backup
Second_start_without_changes_creates_no_backup
Daily_backup_runs_once_per_24h_and_keeps_7       // mit FakeTimeProvider über 10 Tage
Failing_cleanup_task_does_not_stop_others
Unwritable_data_directory_fails_with_path_and_uid  // Review Focus 5
```

- [ ] **Step 3:** `dotnet test` → Fehlschläge.
- [ ] **Step 4: Implementieren.** Sicherung mit `VACUUM INTO`, erst in eine `.tmp`-Datei, dann umbenennen. Je Präfix bleiben die 7 neuesten. `DailyBackupTask` ist ein `ICleanupTask` und legt `daily-*` an, wenn die neueste älter als 24 Stunden ist. `CleanupService` ist ein `BackgroundService`, läuft beim Start und dann stündlich, jede Aufgabe im eigenen Scope mit eigenem `try/catch`. UTC-Konvertierung über `ConfigureConventions`.
- [ ] **Step 5:** Kern-Migration mit `dotnet ef migrations add Initial` erzeugen (lokales Tool, 11.0.1).
- [ ] **Step 6:** `dotnet test` → grün. Commit `feat: zentrale SQLite-Datenbank mit Modulmigrationen`.

### Task 3: Host, Login und geschützte Modulrouten

**Files:** `src/Toolbox.Host/{Program.cs,Modules/ModuleMapper.cs,Endpoints/CoreEndpoints.cs}`, `src/Toolbox.Host/Auth/{AuthSetup,UserSessions,CurrentUser,OriginCheck}.cs`, `tests/Toolbox.Tests/{ToolboxFactory,SessionTests,ModuleRoutingTests}.cs`

**Interfaces – Consumes:** `ModuleCatalog`, `DatabaseMigrator`, `CoreDbContext`

**Produces:**

```csharp
public sealed class UserSessions {
    Task<ClaimsPrincipal?> CreateAsync(string issuer, string subject, string name, CancellationToken ct); // null = gesperrt
    Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken ct);
}
public static class ToolboxClaims { UserId = "uid"; Name = "name"; Stamp = "stamp"; Kind = "kind"; Module = "module"; } // Kind: "session" | "token"
public sealed record ModuleAccessRequirement(string ModuleId) : IAuthorizationRequirement;
// Policy "session": verlangt Kind == "session"
// Tests: ToolboxFactory.CreateSessionClient(string name), .CreateAnonymousClient()
```

Konfiguration: `Auth:Authority`, `Auth:ClientId`, `Auth:ClientSecret` oder `Auth:ClientSecretFile`, `Modules:Paths`, `Modules:Enabled`, `Data:Directory`, `Proxy:KnownNetworks`. Fehlt ein Auth-Wert, bricht der Start ab und nennt den Schlüssel.

- [ ] **Step 1: `ToolboxFactory` schreiben** (`WebApplicationFactory<Program>`, Basisadresse `https://localhost`). Werte mit `UseSetting` setzen, da `Program` sie vor `Build()` liest. Ein nur im Test registrierter `IStartupFilter` bietet `/test/login?name=` und ruft `UserSessions.CreateAsync` und `SignInAsync` auf, also denselben Weg wie OIDC.
- [ ] **Step 2: Tests schreiben, die fehlschlagen**

```csharp
Anonymous_api_call_returns_401_problem_details    // kein Redirect; gilt für /api/me und /api/good/ping
Anonymous_docs_redirects_to_login
Session_can_call_module                           // /api/good/ping → "pong"
Module_with_AllowAnonymous_is_not_mapped          // /api/anonymous/... → 404, Fehler in /api/modules
Health_is_public_and_reports_degraded             // 200, Body nur "Degraded", kein Modulname
Same_subject_reuses_user                          // zwei Logins, eine Zeile, geänderter Name übernommen
Disabled_user_is_rejected_immediately             // bestehendes Cookie → 401
New_session_stamp_invalidates_old_cookie
Session_expires_after_8_hours_idle                // FakeTimeProvider
Session_survives_restart                          // zweite Factory, gleicher Datenordner
Foreign_origin_post_is_rejected                   // Origin https://evil.example → 403
Same_origin_post_is_accepted
Login_returns_503_when_authelia_is_down           // Review Focus 3; /api/me mit Cookie weiter 200
Logout_clears_cookie
```

- [ ] **Step 3:** `dotnet test` → Fehlschläge.
- [ ] **Step 4: Anmeldung implementieren.** Cookie `__Host-toolbox`: HttpOnly, Secure, Lax, 8 Stunden gleitend, bei jeder Anfrage über `IsValidAsync` geprüft. OIDC: Code Flow, PKCE, `ResponseMode=query`, `MapInboundClaims=false`, `GetClaimsFromUserInfoEndpoint=true`, Scopes `openid profile`, Name aus `preferred_username`. In `OnTicketReceived` ersetzt der Principal aus `CreateAsync` den von Authelia; bei `null` folgt 403. Abgebrochener Login (`OnRemoteFailure`) → 400 statt 500. Data-Protection-Schlüssel nach `<data>/keys`.
- [ ] **Step 5: Herkunftsprüfung implementieren.** Gilt für POST, PUT, PATCH, DELETE ohne Bearer-Header: `Sec-Fetch-Site` muss `same-origin` oder `none` sein; fehlt der Header, muss ein vorhandener `Origin` zum Host passen; sonst 403.
- [ ] **Step 6: `ModuleMapper` implementieren.** Jedes Modul mappt auf einen eigenen temporären `IEndpointRouteBuilder` mit der Gruppe `/api/<id>` samt Login-Pflicht und `ModuleAccessRequirement`. Enthält ein Endpunkt `IAllowAnonymous` oder wirft das Modul, folgt `ModuleEntry.Fail`. Nur sonst kommen seine `DataSources` in die App. Sitzungen erfüllen die Anforderung immer.
- [ ] **Step 7: Übrige Verdrahtung:** `/health`, `/login`, `/logout`, `/api/me` → `{id, name}`, `/api/modules` → `[{id, active, error}]`; Problem Details; JSON-Logs; für `/api` die Header `Cache-Control: no-store` und `X-Content-Type-Options: nosniff`. Reihenfolge beim Start: Module laden → Build → Migration → Mapping → Run.
- [ ] **Step 8:** `dotnet test` → grün. Commit `feat: Login über OIDC und geschützte Modulrouten`.

### Task 4: API-Tokens, Rate-Limit und Sperrbefehl

**Files:** `src/Toolbox.Host/Auth/{TokenService,TokenAuthenticationHandler,FailedTokenLimiter}.cs`, `src/Toolbox.Host/Endpoints/TokenEndpoints.cs`, `src/Toolbox.Host/Cli/UserCommand.cs`, `tests/Toolbox.Tests/{TokenTests,UserCommandTests}.cs`

**Interfaces – Consumes:** `CoreDbContext`, `ToolboxClaims`, `ModuleAccessRequirement`, Policy `session`

**Produces:**

```csharp
public sealed record CreateTokenRequest(string Name, string[] Modules, int? ExpiresInDays);
public sealed record CreatedToken(Guid Id, string Token, DateTime ExpiresAt);
public sealed record TokenInfo(Guid Id, string Name, string[] Modules, DateTime CreatedAt, DateTime ExpiresAt);
// Tests: ToolboxFactory.CreateTokenClient(string name, params string[] modules)
// CLI: toolbox user list | disable <name> | enable <name>   Exitcode 0 bei Erfolg, 1 bei Fehler
```

- [ ] **Step 1: Tests schreiben, die fehlschlagen**

```csharp
Token_has_prefix_and_is_stored_only_as_hash    // "tbx_" + 43 Zeichen; Klartext nicht in der DB
Token_can_call_allowed_module                  // 200
Token_for_other_module_returns_403
Token_cannot_manage_tokens                     // GET/POST/DELETE /api/tokens → 403
Default_expiry_is_90_days
Expiry_outside_1_to_365_returns_400
Unknown_or_empty_modules_return_400
Expired_revoked_or_garbage_token_returns_401
User_sees_and_deletes_only_own_tokens          // fremde ID → 404
Bearer_header_wins_over_cookie                 // ungültiges Token + gültiges Cookie → 401
Eleventh_failure_per_minute_returns_429        // nach einer Minute wieder möglich
Spoofed_forwarded_for_does_not_bypass_limit    // Review Focus 4
Disable_blocks_session_and_deletes_tokens
Enable_allows_new_login_but_not_old_cookie
Unknown_user_name_returns_exit_code_1
```

- [ ] **Step 2:** `dotnet test` → Fehlschläge.
- [ ] **Step 3: Implementieren.** 32 Zufallsbytes als Base64Url, gespeichert als SHA-256-Hex. Ein Policy-Schema wählt bei `Authorization: Bearer` das Token-Schema, sonst das Cookie. Die erlaubten Module werden als `Module`-Claims gesetzt. Der Limiter zählt nur Fehlversuche, 10 je IP und Minute, im Speicher. `ForwardedHeaders` akzeptiert nur `Proxy:KnownNetworks`, `ForwardLimit = null`.
- [ ] **Step 4: CLI implementieren.** `Program` prüft `args[0] == "user"` vor dem Aufbau des Webservers. `disable` setzt `Disabled`, erneuert `SessionStamp` und löscht die Tokens. Passen mehrere Nutzer auf den Namen, Abbruch mit Hinweis.
- [ ] **Step 5:** `dotnet test` → grün. Commit `feat: API-Tokens und Nutzersperre`.

### Task 5: Modul Snippets

**Files:** `src/Modules/Toolbox.Snippets/{SnippetsModule,Snippet,SnippetsDbContext,SnippetEndpoints,ExpiredSnippetsCleanup}.cs`, `Migrations/`, `tests/Toolbox.Tests/SnippetTests.cs`

**Interfaces – Consumes:** nur `Toolbox.Abstractions`

**Produces:**

```csharp
public class Snippet { Guid Id; Guid UserId; string Content; string? Title; DateTime CreatedAt; DateTime? ExpiresAt; } // ExpiresAt null = angepinnt
public sealed record CreateSnippet(string Content, string? Title, bool Pinned, DateTime? ExpiresAt);
public sealed record UpdateSnippet(string? Title, bool? Pinned, DateTime? ExpiresAt);  // fehlend = unverändert, Title "" = entfernen
public sealed record SnippetDto(Guid Id, string? Title, string Content, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);
public sealed record SnippetListItem(Guid Id, string? Title, string Preview, DateTime CreatedAt, DateTime? ExpiresAt, bool Pinned);
public sealed record SnippetPage(SnippetListItem[] Items, int Page, int PageSize, int Total);
```

- [ ] **Step 1: Tests schreiben, die fehlschlagen**

```csharp
Post_text_then_latest_raw_returns_same_text       // 201 mit Location; Abruf mit zweitem Client per Token
Raw_is_byte_identical                             // Review Focus 1: "Grüße 👋\r\n", mit BOM, ohne Zeilenende
Post_json_with_title_and_pin
Raw_is_text_plain_with_nosniff                    // Inhalt "<script>"
List_is_newest_first_and_paged                    // Standard 50, pageSize > 200 → 400
Preview_has_at_most_200_chars_and_keeps_emoji_whole
Foreign_snippet_returns_404                       // GET, raw, PATCH, DELETE
Latest_without_snippets_returns_404
Default_expiry_is_7_days_and_expired_is_invisible // vor dem Aufräumen, auch in list und latest
Cleanup_deletes_expired_but_not_pinned
Pin_clears_expiry_and_unpin_restarts_7_days
Invalid_input_returns_400                         // leerer Inhalt, Ablauf in der Vergangenheit, Pin + Ablauf, ungültiges UTF-8
Exactly_1_MiB_is_accepted_and_one_byte_more_is_413 // 1.048.576 Bytes UTF-8, für text/plain und JSON
Other_content_type_returns_415
Fifty_parallel_posts_all_succeed                  // Review Focus 2
```

- [ ] **Step 2:** `dotnet test` → Fehlschläge.
- [ ] **Step 3: Implementieren.** `text/plain` als Bytes lesen und mit strengem `UTF8Encoding` dekodieren, kein `StreamReader` (er entfernt das BOM). Für JSON gilt ein Request-Limit von 8 MiB, weil Escapes den Text vergrößern; entscheidend ist die Größe des Inhalts. Sortierung nach `CreatedAt`, dann `Id`, jeweils absteigend. Index auf `(UserId, CreatedAt)`.
- [ ] **Step 4:** Migration `Initial` erzeugen, dafür ein `IDesignTimeDbContextFactory` im Modul.
- [ ] **Step 5:** `dotnet test` → grün. Commit `feat: Modul Snippets`.

### Task 6: Testseite, Container und Anleitungen

**Files:** `src/Toolbox.Host/Program.cs`, `Dockerfile`, `.dockerignore`, `compose.example.yml`, `docs/{authelia,modul-schreiben}.md`, `tests/Toolbox.Tests/DocsTests.cs`

- [ ] **Step 1: Tests schreiben, die fehlschlagen**

```csharp
Openapi_requires_login_and_lists_module_routes    // /openapi/v1.json enthält "/api/snippets" und "/api/tokens"
Docs_page_loads_no_external_scripts               // HTML enthält kein fremdes script-src
```

- [ ] **Step 2:** OpenAPI und Scalar unter `/docs` einbinden, beide mit Policy `session`. `dotnet test` → grün.
- [ ] **Step 3: Dockerfile.** Mehrstufig, `sdk:11.0` → `aspnet:11.0` (Debian, wegen späterer nativer Bibliotheken). Host nach `/app`, Snippets nach `/app/modules/snippets`, `USER app`, Port 8080, `/usr/local/bin/toolbox` als Startbefehl. `Modules:Paths` ist im Image `/app/modules` und `/modules`.
- [ ] **Step 4: Anleitungen.** `docs/authelia.md` enthält den Client-Eintrag mit `authorization_policy: two_factor`, `require_pkce: true`, `pkce_challenge_method: S256`, `token_endpoint_auth_method: client_secret_post`, Redirect `https://<host>/signin-oidc`, dazu das Erzeugen des Secret-Hashes; Feldnamen vorher gegen die offizielle Authelia-Doku prüfen. Außerdem: `Proxy:KnownNetworks` und Ordnerrechte auf Unraid. `docs/modul-schreiben.md` führt vom leeren Projekt bis zum Ablegen in `/modules`.
- [ ] **Step 5: Container prüfen.** Image bauen, mit temporärem Datenordner und Platzhalterwerten für Auth starten:
  - `GET /health` → 200 `Healthy`, `GET /api/snippets` → 401
  - `docker exec … id -u` → nicht 0, `docker exec … toolbox user list` → Exitcode 0
  - Testmodul nach `/modules/good` legen, neu starten → `GET /api/good/ping` → 401 statt 404
- [ ] **Step 6: Login von Hand prüfen.** Lokale Authelia im Container mit Testnutzer und TOTP: Login → `/docs` → Token erstellen → Snippet per `curl` ablegen und abholen. Testdaten nicht committen.
- [ ] **Step 7:** Commit `feat: Container, API-Testseite und Anleitungen`.

## Zuordnung zu "Fertig, wenn"

| Kriterium | Nachweis |
|---|---|
| 1 Login mit zwei Faktoren | Task 6, Step 6 |
| 2 Snippet zwischen Rechnern | Task 5 und Task 6, Step 6 |
| 3 Neues Modul nach Neustart | Task 1, Task 3 und Task 6, Step 5 |
| 4 Defektes Modul stört nicht | Task 1, 2 und 3 |
| 5 Nutzer getrennt | Task 4 und 5 |
| 6 Token nur für sein Modul | Task 4 |
| 7 Neustart ohne Verlust | Task 3 |
