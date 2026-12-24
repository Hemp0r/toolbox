# Toolbox: MCP je Modul Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Jedes Modul hat unter `/api/<id>/mcp` einen MCP-Endpunkt für Agenten im eigenen Netz, geschützt durch eigenen Port, IP-Whitelist und Agenten-Token.

**Architecture:** Module melden Werkzeuge über den Vertrag an, der Kern stellt sie zustandslos über das MCP-Paket bereit. Ein eigener Port nimmt nur direkte Verbindungen erlaubter Adressen an; Nutzer, Module und Recht kommen aus einem Agenten-Token, das nur dort gilt. Routen und Werkzeuge der Snippets benutzen denselben Dienst.

**Tech Stack:** .NET 11, ModelContextProtocol.AspNetCore 2.5.0, EF Core 11.0.1 (SQLite), Blazor WebAssembly, xUnit v3, bUnit

**Spec:** `docs/superpowers/specs/2026-12-24-mcp-je-modul-design.md`

## Global Constraints

- `net11.0`, Nullable aktiv, Warnungen sind Fehler, Versionen zentral in `Directory.Packages.props`.
- Einziges neues Paket: `ModelContextProtocol.AspNetCore` 2.5.0, nur in `Toolbox.Host`; in `Toolbox.Tests` zusätzlich `ModelContextProtocol.Core` 2.5.0. `Toolbox.Abstractions` und die Module sehen keine Typen daraus.
- Normale API, Desktop-App und bestehende Tokens verhalten sich unverändert.
- Logs enthalten weder Inhalte noch Tokens. Texte und Kommentare auf Deutsch.
- Bestehende Tests bleiben inhaltlich unverändert, außer wo ein Task es nennt.
- Commits enden mit `Co-Authored-By:` und dem Namen des ausführenden Modells.
- Testbefehl: `dotnet build && dotnet test --no-build --project tests/Toolbox.Tests --filter-class "*<Klasse>" | grep -v '^{'`
- Ganze Suite: `dotnet build && dotnet test --no-build --solution Toolbox.slnx | grep -v '^{'`

## Review Focus

1. Absenderadresse unbekannt: 403, nicht durchlassen. (Task 3)
2. IPv4-Absender kommt als `::ffff:192.168.1.20` an: passt trotzdem auf `192.168.1.20/32`. (Task 3)
3. Agent lässt ein Argument weg oder schickt den falschen Typ: lesbarer Fehler ohne Interna, der nächste Aufruf geht. (Task 4)
4. Token wird widerrufen, während der Agent verbunden ist: schon der nächste Aufruf bekommt 401. (Task 4)
5. 1 MiB Text mit Emoji, CRLF und BOM über MCP: kommt zeichengleich zurück. (Task 4)

## Dateien

```
src/Toolbox.Abstractions/      IModule (MapTools), ModuleTools.cs, RejectedException.cs
src/Toolbox.Host/Mcp/          McpSettings.cs, McpGate.cs (Port, Umweg, Whitelist), McpTools.cs (Paket)
src/Toolbox.Host/Modules/ModuleMapper.cs
src/Modules/Toolbox.Snippets/  SnippetService.cs, SnippetTools.cs, SnippetEndpoints (nur noch HTTP)
src/Toolbox.Web/Pages/Tokens.razor
tests/Toolbox.Tests/           AgentTokenTests, McpGateTests, McpTests, SnippetToolsTests
```

---

### Task 1: Snippet-Logik von HTTP trennen

**Files:**
- Create: `src/Toolbox.Abstractions/RejectedException.cs`, `src/Modules/Toolbox.Snippets/SnippetService.cs`
- Modify: `src/Modules/Toolbox.Snippets/{SnippetEndpoints,SnippetsModule}.cs`, `src/Toolbox.Host/Modules/ModuleMapper.cs`, `tests/Toolbox.TestModule/TestModule.cs`, `tests/Toolbox.Tests/ModuleRoutingTests.cs`

**Interfaces – Produces:**

```csharp
// Abstractions: eine Ablehnung mit Text für den Nutzer. Der Kern macht daraus Problem Details oder einen Werkzeugfehler.
public sealed class RejectedException(string message, int status = 400, string? field = null) : Exception(message) {
    public int Status { get; }  public string? Field { get; }
    public static RejectedException NotFound();   // 404, "Das gibt es nicht oder nicht mehr."
}
// Snippets, als Scoped registriert
internal sealed class SnippetService(SnippetsDbContext db, ICurrentUser user, TimeProvider time) {
    Task<SnippetDto> CreateAsync(CreateSnippet request, CancellationToken ct);
    Task<SnippetPage> ListAsync(int page, int pageSize, CancellationToken ct);
    Task<SnippetDto> GetAsync(Guid id, CancellationToken ct);
    Task<SnippetDto> LatestAsync(CancellationToken ct);
    Task<SnippetDto> UpdateAsync(Guid id, UpdateSnippet request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
}
```

- [ ] **Step 1: Fehlschlagender Test** `Rejection_becomes_problem_details` in `ModuleRoutingTests`. Das Testmodul bekommt die Route `GET /reject`, die `new RejectedException("Testablehnung", 409)` wirft, und `GET /rejectfield` mit `new RejectedException("Testfeld", 400, "title")`. Erwartet: 409, `application/problem+json`, `detail` = `Testablehnung`; bzw. 400 mit `errors.title[0]` = `Testfeld`.
- [ ] **Step 2:** Testbefehl mit `*ModuleRoutingTests`. Erwartet: neuer Test schlägt fehl.
- [ ] **Step 3:** `RejectedException` anlegen; `ModuleMapper` wandelt sie mit einem Endpoint-Filter auf der Modulgruppe um (`Field` gesetzt → `ValidationProblem`, sonst `Problem`).
- [ ] **Step 4:** Prüfungen, Grenzen, Transaktion und Vorschau aus `SnippetEndpoints` nach `SnippetService` verschieben, Meldungen und Statuscodes wörtlich beibehalten. In `SnippetEndpoints` bleiben Body lesen, Medientypen, `raw` und OpenAPI. `raw` lädt weiter nur den Inhalt.
- [ ] **Step 5:** Ganze Suite. Erwartet: grün, `SnippetTests` ohne eine Änderung.
- [ ] **Step 6:** Commit `refactor: Snippet-Logik von den Routen getrennt`.

### Task 2: Agenten-Tokens

**Files:**
- Create: Migration `AgentTokens`, `tests/Toolbox.Tests/AgentTokenTests.cs`
- Modify: `src/Toolbox.Host/Data/ApiToken.cs`, `src/Toolbox.Host/Auth/{TokenService,TokenAuthenticationHandler,UserSessions}.cs` (`ToolboxClaims` steht in `UserSessions.cs`), `src/Toolbox.Host/Endpoints/{TokenEndpoints,ConnectEndpoints}.cs`, `src/Toolbox.Client/{Models,ToolboxClient,ToolboxJsonContext}.cs`, `src/Toolbox.Web/Pages/Tokens.razor` (nur der Aufruf), `tests/Toolbox.Tests/ClientTests.cs`, `tests/Toolbox.Web.Tests/{FakeApi,TokensPageTests}.cs`

**Interfaces – Produces:**

```csharp
public enum TokenAccess { Api, AgentRead, AgentWrite }         // in JSON "api", "agentRead", "agentWrite"; in der Datenbank als Text
class ApiToken { …; TokenAccess Access; }
record CreateTokenRequest(string Name, string[] Modules, int? ExpiresInDays, TokenAccess Access = TokenAccess.Api);
record TokenInfo(Guid Id, string Name, string[] Modules, DateTime CreatedAt, DateTime ExpiresAt, TokenAccess Access);
Task<CreatedToken> TokenService.CreateAsync(Guid userId, string name, string[] modules, TimeSpan lifetime, TokenAccess access, CancellationToken ct);
Task<ClaimsPrincipal?> TokenService.AuthenticateAsync(string secret, bool agent, CancellationToken ct);   // null auch bei falscher Art
ToolboxClaims.Agent = "agent"  (Wert von Kind bei Agenten-Tokens),  ToolboxClaims.Write   // Write nur bei AgentWrite

// Client: eigenes enum TokenAccess mit denselben Werten, TokenInfo mit Access
Task<CreatedToken> CreateTokenAsync(string name, string[] modules, int expiresInDays, TokenAccess access, CancellationToken ct);
```

- [ ] **Step 1: Fehlschlagende Tests** in `AgentTokenTests`:
  - `Agent_token_is_refused_by_the_api` (Theory `agentRead`, `agentWrite`): `GET /api/me`, `GET` und `POST /api/snippets` → 401, und der Versuch zählt im Limit.
  - `Access_defaults_to_api`: `{"name":"x","modules":["snippets"]}` → `access` ist `api`, `POST /api/snippets` geht.
  - `Unknown_access_returns_400`: `"access":"admin"` und `"access":7`.
  - `Tokens_from_before_the_migration_stay_api_tokens`: auf `Initial` migrieren, Token per SQL eintragen, ganz migrieren → Token gilt an der API.
  - `Desktop_app_gets_an_api_token`: über `/api/connect` geholtes Token darf Snippets anlegen und steht als `api` in der Liste.
- [ ] **Step 2:** Testbefehl mit `*AgentTokenTests`. Erwartet: Übersetzungsfehler, weil `TokenAccess` fehlt.
- [ ] **Step 3: Umsetzen.** `dotnet tool restore && dotnet ef migrations add AgentTokens -p src/Toolbox.Host -o Data/Migrations`, in der Migration `defaultValue: "Api"` setzen. `TokenAuthenticationHandler` übergibt vorerst immer `agent: false`. `ConnectEndpoints` und die Seite übergeben `Api`.
- [ ] **Step 4:** Ganze Suite. Erwartet: grün.
- [ ] **Step 5:** Commit `feat: eigene Tokens für KI-Agenten`.

### Task 3: MCP-Port mit IP-Whitelist

**Files:**
- Create: `src/Toolbox.Host/Mcp/{McpSettings,McpGate}.cs`, `tests/Toolbox.Tests/McpGateTests.cs`
- Modify: `src/Toolbox.Host/Program.cs`, `src/Toolbox.Host/Auth/{AuthSetup,TokenAuthenticationHandler}.cs`, `src/Toolbox.Host/Endpoints/TokenEndpoints.cs`, `src/Toolbox.Client/{Models,ToolboxClient,ToolboxJsonContext}.cs`, `tests/Toolbox.Tests/ToolboxFactory.cs`

**Interfaces – Consumes:** `AuthenticateAsync(secret, agent, ct)`, `TokenAccess` (Task 2). **Produces:**

```csharp
public sealed class McpSettings {                               // Singleton, beim Start gelesen
    static McpSettings Read(IConfiguration config);              // InvalidOperationException bei Fehlern
    bool Enabled { get; }  int Port { get; }                     // Vorgabe 8081
    bool Allows(IPAddress? address);
}
app.UseMcpGate();                                               // allererster Schritt, vor UseTrustedProxyHeaders
static bool McpGate.IsMcpRequest(HttpContext context);          // Feature, das nur UseMcpGate setzt
GET /api/tokens/mcp → McpInfo(bool Enabled, int Port)           // nur Sitzung; Client: GetMcpInfoAsync(ct)

// Tests
const string ToolboxFactory.LocalPortHeader = "X-Test-Local-Port";
Task<HttpClient> ToolboxFactory.CreateAgentClient(string name, string module, bool write);   // Port 8081, Absender 192.168.1.20
```

- [ ] **Step 1: Fehlschlagende Tests** in `McpGateTests`. Bis Task 4 gibt es keinen Endpunkt, deshalb heißt durchgelassen hier 401 ohne und 404 mit Agenten-Token.
  - `Only_listed_addresses_pass` (Theory, Liste `192.168.1.20`, `10.0.0.0/8`, `2001:db8:1:2::/64`): `192.168.1.20`, `::ffff:192.168.1.20`, `10.9.8.7`, `2001:db8:1:2::99` kommen durch; `192.168.1.21`, `2001:db8:1:3::1`, `203.0.113.7` und fehlende Adresse → 403, auch mit gültigem Token.
  - `Forwarded_requests_are_refused` (Theory: `X-Forwarded-For`, `X-Forwarded-Proto`, `X-Forwarded-Host`, `X-Real-IP`, `Forwarded`, `Via`, `CF-Connecting-IP`, `CF-Ray`): 403 von erlaubter Adresse mit gültigem Token, jeweils mit und ohne `Proxy:KnownNetworks:0` = `192.168.1.0/24`.
  - `Forged_address_does_not_help`: von `203.0.113.7` mit `X-Forwarded-For: 192.168.1.20` → 403.
  - `Mcp_port_needs_an_agent_token`: ohne Token, mit API-Token und mit Sitzungs-Cookie → 401; nach 10 Fehlversuchen 429.
  - `Only_mcp_paths_exist_on_the_mcp_port`: `/`, `/health`, `/login`, `/api/me`, `/api/snippets`, `/docs` → 404, auch mit Agenten-Token.
  - `Refusals_are_logged_with_address_and_reason`, ohne das Token.
  - `Broken_settings_stop_the_start` (Theory: `abc`, `0.0.0.0/0`, `::/0`, `::ffff:10.0.0.1/128`, `Port` = `0`, `Port` = `8080`): Meldung nennt den Schlüssel, z. B. `Mcp:AllowedNetworks:0`.
  - `Without_entries_the_port_stays_closed`: echter Kestrel-Start als eigener Prozess auf freien Ports, einmal ohne und einmal mit Eintrag; nur mit Eintrag nimmt der MCP-Port Verbindungen an, der normale in beiden Fällen.
- [ ] **Step 2:** Testbefehl mit `*McpGateTests`. Erwartet: Übersetzungsfehler, weil `McpSettings` fehlt.
- [ ] **Step 3: `McpSettings`.** `System.Net.IPNetwork` maskiert Host-Bits selbst und vergleicht `::ffff:`-Adressen richtig; Adressen ohne `/` bekommen `/32` oder `/128`.
- [ ] **Step 4: Port öffnen,** nur wenn `Enabled`: Der Port wird an die schon gesetzten `urls` oder sonst an `http_ports` angehängt, damit der normale Port bleibt.
- [ ] **Step 5: `McpGate`.** Entscheidet nur nach `Connection.LocalPort`, nie nach dem Host-Header. Auf dem MCP-Port: Prüfungen 1 und 2 der Spec, dann 404 für alles außer `/api/<id>/mcp`. Auf jedem anderen Port ist `/api/<id>/mcp` 404. Log: `LogWarning("MCP-Anfrage von {Address} abgelehnt: {Reason}", …)`.
- [ ] **Step 6: Anmeldung.** Die Auswahl in `AuthSetup` nimmt bei `IsMcpRequest` immer das Token-Schema, nie das Cookie; der Handler übergibt dann `agent: true`. Unbekannte Module liefern ohne Token 401, damit niemand Module erraten kann.
- [ ] **Step 7:** Ganze Suite. Erwartet: grün.
- [ ] **Step 8:** Commit `feat: eigener Port für MCP, nur für erlaubte Adressen`.

### Task 4: MCP-Endpunkt je Modul und Werkzeuge für Snippets

**Files:**
- Create: `src/Toolbox.Abstractions/ModuleTools.cs`, `src/Toolbox.Host/Mcp/McpTools.cs`, `src/Modules/Toolbox.Snippets/SnippetTools.cs`, `tests/Toolbox.Tests/{McpTests,SnippetToolsTests}.cs`
- Modify: `src/Toolbox.Abstractions/IModule.cs`, `src/Toolbox.Host/{Program.cs,Toolbox.Host.csproj,Modules/ModuleMapper.cs}`, `src/Modules/Toolbox.Snippets/SnippetsModule.cs`, `Directory.Packages.props`, `tests/Toolbox.TestModule/TestModule.cs`, `tests/Toolbox.Tests/{Toolbox.Tests.csproj,ToolboxFactory.cs,ModuleRoutingTests.cs,McpGateTests.cs}`

**Interfaces – Consumes:** `SnippetService`, `RejectedException` (Task 1); Claims `Agent` und `Write` (Task 2); `CreateAgentClient` (Task 3). **Produces:**

```csharp
public interface IModule { …; void MapTools(ModuleTools tools); }
public sealed class ModuleTools {
    void Read(string name, string description, Delegate handler);
    void Write(string name, string description, Delegate handler, bool destructive = false);
    IReadOnlyList<ModuleTool> All { get; }
}
public sealed record ModuleTool(string Name, string Description, Delegate Handler, bool Writes, bool Destructive);
// Parameter beschreibt System.ComponentModel.DescriptionAttribute; Dienste und CancellationToken wie bei den Routen.

services.AddToolboxMcp();                                     // vor catalog.ConfigureServices
Task<McpClient> ToolboxFactory.CreateMcpClient(string name, string module, bool write);   // auf Basis von CreateAgentClient
```

- [ ] **Step 1: Fehlschlagende Tests** in `McpTests`. Das Testmodul meldet `<id>_ping` (lesen, gibt `pong`) und `<id>_change` (schreiben) an, dazu `<id>_crash` (lesen, wirft `InvalidOperationException("geheim")`). Ordner `notools` meldet nichts an, `badtool` meldet `falsch` an, `doubletool` zweimal `doubletool_a`, `mcproute` belegt die Route `/mcp`.
  - `Agent_lists_and_calls_tools`: mit Schreibrecht drei Werkzeuge, `good_ping` liefert `pong`; `good_ping` ist als `ReadOnly` gekennzeichnet, `good_change` nicht.
  - `Read_only_agent_cannot_see_or_call_write_tools`: `good_change` fehlt in der Liste, ein Aufruf scheitert, und das Werkzeug lief nicht.
  - `Mcp_is_missing_on_the_normal_port`: `POST /api/good/mcp` mit Sitzung und mit API-Token → 404.
  - `Agent_token_for_other_module_returns_403`.
  - `Revoked_token_stops_working_at_once`: nach `DELETE /api/tokens/{id}` und nach dem Sperren des Nutzers antwortet derselbe Endpunkt mit 401.
  - `Module_without_valid_tools_is_skipped` (Theory `notools`, `badtool`, `doubletool`, `mcproute`): Modul inaktiv mit Grund unter `/api/modules`, seine Routen 404, `/api/good/ping` und `good_ping` gehen weiter.
  - `Unexpected_error_hides_details`: `good_crash` → `IsError`, Text ohne `geheim`; der nächste Aufruf von `good_ping` geht.
  - `Mcp_is_not_in_the_api_description`: `/openapi/v1.json` enthält kein `/mcp`.
- [ ] **Step 2: Fehlschlagende Tests** in `SnippetToolsTests`:
  - `Agent_creates_reads_changes_and_deletes`: Rundlauf über alle sechs Werkzeuge; `snippets_delete` ist als `Destructive` gekennzeichnet; das Ergebnis ist auch über `/api/snippets` desselben Nutzers sichtbar.
  - `Text_survives_unchanged`: genau 1 MiB aus Umlauten, Emoji, CRLF und führendem BOM kommt über `snippets_get` und `snippets_latest` zeichengleich zurück; ein Byte mehr → `IsError` mit `Ein Snippet darf höchstens 1 MiB Text enthalten.`
  - `Foreign_snippets_stay_hidden`: Bens Agent sieht Annas Snippet nicht in der Liste; `get`, `update` und `delete` liefern `Das gibt es nicht oder nicht mehr.`
  - `Wrong_arguments_give_a_readable_error` (Theory: `content` fehlt; `id` ist `"abc"`): `IsError` mit `Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.`, danach geht `snippets_list`.
  - `Content_is_never_logged`: ein eindeutiger Text aus `snippets_create` steht in keiner Logzeile.
- [ ] **Step 3:** Testbefehl mit `*McpTests`. Erwartet: Übersetzungsfehler, weil `MapTools` fehlt.
- [ ] **Step 4: Vertrag und Prüfung.** `ModuleMapper` ruft `MapTools` nach `MapEndpoints` im selben `try` auf und lehnt ab bei: keinem Werkzeug (`"Das Modul meldet keine MCP-Werkzeuge an (MapTools)."`), Namen außerhalb `^<id>_[a-z0-9_]+$`, doppelten Namen, eigener Route auf oder unter `/api/<id>/mcp`. Das gilt auch, wenn MCP aus ist.
- [ ] **Step 5: `McpTools`.** `AddMcpServer().WithHttpTransport(…)` mit `SessionMode = Stateless`. `ConfigureSessionOptions` liest die Werkzeuge des Moduls aus den Metadaten des Endpunkts und setzt `ToolCollection` auf alle oder, ohne `Write`-Claim, nur die lesenden. Je Werkzeug einmal beim Start `McpServerTool.Create(handler, new() { Services = app.Services, Name, Description, ReadOnly = !Writes, Destructive, OpenWorld = false })`, umhüllt von einem `DelegatingMcpServerTool`: `RejectedException` → `CallToolResult { IsError = true }` mit ihrem Text, `JsonException` und `ArgumentException` → der Text aus Step 2, alles andere wird geloggt und bekommt `Unerwarteter Fehler. Die Ursache steht im Log der Toolbox.`. Logfilter `ModelContextProtocol` auf `Warning`, denn `Trace` enthält ganze Nachrichten.
- [ ] **Step 6: Route.** `MapMcp("/api/<id>/mcp")` auf einer eigenen Gruppe, die `Kind` = `agent` und den `Module`-Claim des Moduls verlangt, mit `ExcludeFromDescription()`. `Module_cannot_take_an_endpoint_name_of_the_core` braucht zusätzlich `AddToolboxMcp()`. In `McpGateTests` heißt durchgelassen jetzt: mit Agenten-Token weder 401 noch 403.
- [ ] **Step 7: `SnippetTools`** mit den sechs Werkzeugen der Spec über `SnippetService`: `snippets_list(page = 1, pageSize = 50)`, `snippets_get(id)`, `snippets_latest()`, `snippets_create(content, title?, pinned = false, expiresAt?)`, `snippets_update(id, title?, pinned?, expiresAt?)`, `snippets_delete(id)`. Beschreibungen auf Deutsch, mit Ablauf nach 7 Tagen, der Grenze von 1 MiB und dem Hinweis, dass ein fehlendes Feld bei `update` unverändert bleibt.
- [ ] **Step 8:** Ganze Suite. Erwartet: grün.
- [ ] **Step 9:** `dotnet publish src/Modules/Toolbox.Snippets -c Release -o "$(mktemp -d)/snippets"`. Erwartet: im Ordner keine `ModelContextProtocol*`-Datei.
- [ ] **Step 10:** Commit `feat: MCP-Endpunkt je Modul`.

### Task 5: Token-Seite

**Files:**
- Modify: `src/Toolbox.Web/{Pages/Tokens.razor,wwwroot/app.css}`, `tests/Toolbox.Web.Tests/{TokensPageTests,FakeApi}.cs`

**Interfaces – Consumes:** `CreateTokenAsync(…, access, ct)`, `TokenInfo.Access` (Task 2), `GetMcpInfoAsync` (Task 3).

- [ ] **Step 1: Fehlschlagende bUnit-Tests:**
  - `Script_or_app_is_the_default`: gesendet wird `{"name":"Laptop","modules":["snippets"],"expiresInDays":90,"access":"api"}`; „Recht“ ist nicht zu sehen.
  - `Agent_token_is_read_only_by_default`: nach Wahl von „KI-Agent“ wird `"access":"agentRead"` gesendet, mit „Lesen und schreiben“ `"access":"agentWrite"`.
  - `All_active_modules_can_be_chosen`: aktive Module `snippets` und `links` stehen zur Wahl, ein inaktives nicht. Bei genau einem ist es vorausgewählt. Ohne Auswahl erscheint `Bitte mindestens ein Modul wählen.`, und nichts wird gesendet.
  - `Agent_token_shows_where_to_connect`: `http://<Adresse der Toolbox im Heimnetz>:8081/api/snippets/mcp` je Modul; ist MCP aus, stattdessen `MCP ist ausgeschaltet. Erlaubte Adressen stehen in Mcp__AllowedNetworks.`
  - `List_shows_what_a_token_is_for`: `KI-Agent, nur lesen, Snippets, läuft in 88 Tagen ab`, `KI-Agent, lesen und schreiben, Snippets, läuft in 88 Tagen ab`; API-Tokens wie bisher `Snippets, läuft in 88 Tagen ab`.
- [ ] **Step 2:** `dotnet build && dotnet test --no-build --project tests/Toolbox.Web.Tests | grep -v '^{'`. Erwartet: die neuen Tests schlagen fehl.
- [ ] **Step 3: Seite umsetzen** nach der Skizze der Spec. Einleitung: `Mit einem Token melden sich Skripte, die Desktop-App und KI-Agenten an.` Bei „KI-Agent“ zusätzlich: `Was ein Agent liest, geht an seinen KI-Anbieter.` `ModuleHint` erscheint hier nur noch, wenn gar kein Modul aktiv ist, mit dem Text `Kein Modul ist aktiv.`; auf der Snippets-Seite bleibt er, wie er ist.
- [ ] **Step 4:** Tests wie Step 2. Erwartet: grün.
- [ ] **Step 5:** Im Browser bei 1280 und 390 px prüfen: Anlegen beider Arten, Kopieren, Widerrufen, nur mit Tastatur, Konsole ohne Fehler.
- [ ] **Step 6:** Commit `feat: Tokens für KI-Agenten auf der Webseite`.

### Task 6: Neue Module, Anleitung und Abnahme

**Files:**
- Create: `docs/mcp.md`
- Modify: `.claude/skills/neues-modul/{SKILL.md,scripts/modul.cs}`, `docs/{modul-schreiben,authelia,oberflaeche}.md`, `compose.example.yml`, `Dockerfile` (`EXPOSE 8081`), `.github/image-testen.sh`, beide Specs (Status; Modulvertrag im Kern-Entwurf)

**Interfaces – Consumes:** `MapTools`, `ModuleTools`, `RejectedException`, `CreateMcpClient`.

- [ ] **Step 1: Vorlagen.** Ohne Datenbank: Lesewerkzeug `<id>_gruss`. Mit Datenbank: `<Eintrag>Service` nach dem Muster von `SnippetService`, von Routen und Werkzeugen benutzt; `<id>_list` und `<id>_get` lesen, `<id>_create` und `<id>_delete` schreiben. Die Testvorlagen prüfen Aufruf, fehlendes Schreibrecht und fremde Einträge über MCP.
- [ ] **Step 2: Vorlagen erproben,** beide Arten:
  ```bash
  dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Hallo
  dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link
  dotnet run .claude/skills/neues-modul/scripts/modul.cs -- migration Links Initial
  dotnet build && dotnet test --no-build --project tests/Toolbox.Tests --filter-class "*HalloTests" --filter-class "*LinksTests" | grep -v '^{'
  ```
  Erwartet: grün ohne Nacharbeit. Danach genau die davon angelegten Ordner und Dateien löschen und die drei Einträge (`Toolbox.slnx`, `Toolbox.Tests.csproj`, `ModuleFolders.cs`) zurücknehmen; `git status` zeigt nur die Änderungen dieses Tasks.
- [ ] **Step 3: Anleitungen.** `mcp.md`: Einstellungen, Port nur an die LAN-Adresse binden, nie in nginx, Cloudflare-Tunnel oder Router eintragen, Befehl unten, Prüfen der gesehenen Adresse über die Logzeile einer abgelehnten Anfrage, Warnung vor der Gateway-Adresse, bei eigener LAN-Adresse des Containers (`br0`) ohne `ports`, Fehlertabelle für 401, 403 und 404. `oberflaeche.md`: für das Token von Hand „Skript oder App“ wählen. `modul-schreiben.md`: Abschnitt „MCP-Werkzeuge“, `mcp` als reservierter Pfad, eigene Module brauchen `MapTools` und einen neuen Build. `authelia.md`: Verweis. `compose.example.yml`: auskommentierter Block aus der Spec. `SKILL.md`: Werkzeuge im Ablauf, Hinweis zur Token-Seite entfernen.
  ```bash
  claude mcp add --transport http toolbox-snippets http://<lan-ip-des-servers>:8081/api/snippets/mcp --header "Authorization: Bearer $TBX_TOKEN"
  ```
- [ ] **Step 4: Abnahme mit Claude Code** gegen eine lokale Toolbox: Kern mit temporärem Datenordner, Platzhaltern für `Auth__*` und `Mcp__AllowedNetworks__0` = `127.0.0.1/32` starten, Nutzer und zwei Agenten-Tokens (lesen; schreiben) direkt in die temporäre Datenbank eintragen. Mit `claude -p` und einer `--mcp-config` nur für diesen Aufruf: auflisten, lesen, anlegen; mit dem lesenden Token scheitert das Anlegen. Danach Prozess beenden und Ordner löschen.
- [ ] **Step 5: Image.** `.github/image-testen.sh` prüft zusätzlich: ohne `Mcp__AllowedNetworks` ist Port 8081 zu. `docker build -t toolbox:test . && bash .github/image-testen.sh toolbox:test`. Erwartet: `Läuft: Kern und Module sind bereit, ohne Anmeldung kommt 401.`
- [ ] **Step 6:** Ganze Suite grün, Status der Spec auf `umgesetzt`, Commit `feat: neue Module mit MCP, Anleitung für KI-Agenten`.
