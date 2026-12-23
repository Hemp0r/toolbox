# Toolbox: Webseite und Desktop-App Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eine Webseite für Snippets und Tokens und eine kleine Desktop-App, die die Zwischenablage sendet und Snippets holt.

**Architecture:** `Toolbox.Client` kapselt die HTTP-API und wird von beiden benutzt. `Toolbox.Web` (Blazor WebAssembly) liefert der Kern selbst aus, nur mit Sitzung. `Toolbox.Desktop` (Avalonia) meldet sich mit einem API-Token an; Betriebssystem-Eigenheiten stecken hinter vier kleinen Schnittstellen.

**Tech Stack:** .NET 11, Blazor WebAssembly 11.0.1, Avalonia 12.2.2, xUnit v3 4.0.4, bUnit 2.15.2, Avalonia.Headless.XUnit 12.2.2

**Spec:** `docs/superpowers/specs/2026-12-24-oberflaeche-design.md`

## Global Constraints

- `net11.0`, Nullable aktiv, Warnungen sind Fehler, zentrale Paketversionen in `Directory.Packages.props`.
- Paketversionen: `Microsoft.*` 11.0.1, Avalonia 12.2.2, bUnit 2.15.2, `xunit.v3` 4.0.4. Keine weiteren Laufzeitpakete, vor allem keine für UI-Komponenten, Tastenkürzel oder Schlüsselbund.
- Kein `dotnet workload install` nötig, weder zum Bauen noch im Dockerfile.
- Texte der Oberfläche auf Deutsch, Aussehen und Wortlaut nach dem Mockup. Farben: Grund `#EDF1EF`, Text `#15211F`, Nebentext `#4A5B57`, Akzent `#0B5D52`, Gefahr `#A3261B`. Bedienelemente mindestens 44 px hoch, Kontrast mindestens 4,5:1, alles per Tastatur bedienbar.
- Keine Anfragen an fremde Hosts, auch nicht für Schriften (Systemschriften).
- Logs, Fehlermeldungen und Befehlszeilen enthalten weder Snippet-Inhalte noch Tokens.
- API, Datenbank und Modulvertrag bleiben unverändert.
- Commits enden mit `Co-Authored-By:` und dem Namen des ausführenden Modells.

## Review Focus

1. Safari erlaubt das Schreiben in die Zwischenablage nur direkt nach dem Klick: „Kopieren“ muss auch gehen, wenn der Inhalt erst geladen wird. (Task 2)
2. Sitzung läuft ab, während jemand tippt: Speichern führt zum Login, der Text ist danach noch da. (Task 2)
3. Cloudflare speichert `.js` und `.css` von sich aus: keine Antwort mit `Set-Cookie` darf öffentlich cachebar sein. (Task 1)
4. Tastenkürzel schon von einer anderen App belegt: verständlicher Hinweis, die App läuft weiter. (Task 4)
5. Kein Netz, falsches oder abgelaufenes Token, Toolbox antwortet mit Weiterleitung oder HTML: Hinweis mit Ursache, kein Absturz, Zwischenablage bleibt unverändert. (Task 3)

## Dateien

```
src/Toolbox.Client/     ToolboxClient, Datentypen, ToolboxJsonContext, ToolboxException
src/Toolbox.Web/        wwwroot/, Layout, Pages/{Snippets,Tokens}.razor, Components/SnippetRow.razor
src/Toolbox.Host/Endpoints/Website.cs
src/Toolbox.Desktop/    App, Views/, ViewModels/, Services/, Platform/{Mac,Windows,Linux}/
tests/Toolbox.Web.Tests/  tests/Toolbox.Desktop.Tests/
docs/oberflaeche.md  packaging/desktop.sh
```

---

### Task 1: API-Client und Auslieferung der Webseite

**Files:** `src/Toolbox.Client/*`, `src/Toolbox.Web/*` (nur Gerüst mit Kopfzeile und leeren Seiten), `src/Toolbox.Host/{Endpoints/Website.cs,Endpoints/CoreEndpoints.cs,Auth/AuthSetup.cs,Program.cs}`, `Dockerfile`, `tests/Toolbox.Tests/{ClientTests,WebsiteTests}.cs`

**Interfaces – Produces:**

```csharp
// Toolbox.Client, ohne Abhängigkeit zu ASP.NET Core, JSON per Source Generator (Trimming)
public sealed class ToolboxClient(HttpClient http) {
    Task<Me> GetMeAsync(ct);  Task<IReadOnlyList<ModuleInfo>> GetModulesAsync(ct);
    Task<SnippetPage> ListSnippetsAsync(int page, int pageSize, ct);
    Task<Snippet> CreateSnippetAsync(string content, ct);
    Task<string> GetContentAsync(Guid id, ct);  Task<string?> GetLatestContentAsync(ct); // null, wenn es keines gibt
    Task<Snippet> UpdateSnippetAsync(Guid id, string? title, bool? pinned, ct);  Task DeleteSnippetAsync(Guid id, ct);
    Task<IReadOnlyList<TokenInfo>> ListTokensAsync(ct);  Task<CreatedToken> CreateTokenAsync(string name, string[] modules, int expiresInDays, ct);
    Task RevokeTokenAsync(Guid id, ct);  Task LogoutAsync(ct);
}
public enum ToolboxError { NotSignedIn, Forbidden, NotFound, Rejected, TooManyRequests, Unreachable, Unexpected }
public sealed class ToolboxException : Exception { ToolboxError Error; /* Message: Text aus Problem Details, sonst eigener deutscher Text */ }
```

- [ ] `ClientTests` gegen `ToolboxFactory` mit echtem Snippets-Modul: Rundlauf bytegleich (Umlaute, Emoji, CRLF, BOM), alle Methoden, 401 → `NotSignedIn`, 403 → `Forbidden`, 400/409/413 → `Rejected` mit dem Text der API, 429, Netzfehler und Zeitüberschreitung → `Unreachable`, HTML mit 200 und Weiterleitung → `Unexpected`. Abbruch durch den Aufrufer bleibt `OperationCanceledException`.
- [ ] `ToolboxClient` umsetzen.
- [ ] `WebsiteTests`: `/` und `/tokens` ohne Sitzung → Weiterleitung nach `/login` mit Rücksprung; mit Token 403; mit Sitzung 200 und HTML. Skripte und Stile ohne Sitzung nicht abrufbar. `/api/gibtsnicht` und `/gibtsnicht` bleiben 404. CSP genau: `default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`, dazu `X-Frame-Options: DENY`, `nosniff`, `Referrer-Policy: same-origin`. Keine Antwort hat `Set-Cookie` und eine öffentliche Cache-Angabe; Dateien mit Fingerabdruck im Namen sind `private` und lange cachebar. Login ohne Rücksprung endet auf `/`.
- [ ] Auslieferung umsetzen: `MapStaticAssets` und die zwei Seiten mit der Policy `session`. Anfragen nach statischen Dateien erneuern das Cookie nicht. `index.html` lädt `_framework/blazor.webassembly.js` direkt, ohne Importmap und Platzhalter (die werden hier nicht ersetzt, erprobt).
- [ ] Image bauen und im Browser prüfen: Seite lädt ohne Fehler in der Konsole, `/docs` geht weiter.
- [ ] Commit.

### Task 2: Webseite

**Files:** `src/Toolbox.Web/{Pages,Components,wwwroot}/*`, `tests/Toolbox.Web.Tests/*`

**Interfaces – Consumes:** `ToolboxClient`, `ToolboxException` aus Task 1.

- [ ] bUnit-Tests mit nachgestelltem `HttpMessageHandler`: Liste mit Angepinnten zuerst, Relativzeiten („vor 2 Min.“, „noch 6 Tage“, „angepinnt“), leerer Zustand, Speichern fügt oben ein und leert das Feld, bei Fehler bleibt der Text stehen und die Meldung der API erscheint; Benennen, Anpinnen, Lösen, Löschen; „Mehr laden“; Token anlegen zeigt das Token genau einmal, Widerrufen fragt nach; Modul `snippets` nicht aktiv → Hinweis statt Fehler; Snippet mit `<script>` erscheint als Text.
- [ ] Seiten nach dem Mockup umsetzen. Kopieren über ein kleines JS-Modul mit `ClipboardItem` und Promise, Rückfall auf `writeText`; „Kopiert“ erst nach Erfolg.
- [ ] `NotSignedIn`: Entwurf in `sessionStorage`, dann `/login?returnUrl=<aktueller Pfad>`; danach wiederherstellen und den Eintrag löschen. Nach dem Abmelden ebenfalls löschen.
- [ ] Löschen eines Snippets ohne Rückfrage, aber mit „Rückgängig“ geht mit dieser API nicht: deshalb Rückfrage in der Zeile („Wirklich löschen?“).
- [ ] Im Browser gegen die laufende Toolbox prüfen: alle Wege aus „Fertig, wenn“ 1, bei 1280 und 390 px Breite, nur mit Tastatur, Konsole ohne Fehler.
- [ ] Commit.

### Task 3: Desktop-App, Logik und Fenster

**Files:** `src/Toolbox.Desktop/{App,Program,Views,ViewModels,Services}/*`, `tests/Toolbox.Desktop.Tests/*`

**Interfaces – Consumes:** `ToolboxClient`. **Produces (für Task 4):**

```csharp
public interface ISecretStore { string? Read(); void Write(string token); void Delete(); }
public interface IHotkeys : IDisposable { bool Supported { get; } bool TryRegister(HotkeyAction action, Hotkey key, out string? error); void Clear(); event Action<HotkeyAction> Pressed; }
public interface IAutostart { bool Supported { get; } bool Enabled { get; set; } }
public interface IClipboard { Task<string?> GetTextAsync(); Task SetTextAsync(string text); }
public sealed record Hotkey(KeyModifiers Modifiers, Key Key);   // "Ctrl+Alt+C"
public enum HotkeyAction { Send, Latest }
public sealed class Actions { Task<Notice> SendAsync(ct); Task<Notice> FetchLatestAsync(ct); Task<Notice> FetchAsync(Guid id, ct); }
public sealed record Notice(string Title, string? Detail, bool IsError);
```

- [ ] Tests für `Actions` mit nachgestelltem HTTP: senden, holen, leere Zwischenablage, kein Text, größer als 1 MiB, kein Snippet, alle Fehler aus Review Focus 5; bei jedem Fehler bleibt die Zwischenablage unverändert; zweimal schnell auslösen sendet nur einmal gleichzeitig.
- [ ] Tests für Einstellungen: nur `https` oder `http://localhost`; Token nie in der Einstellungsdatei; kaputte Datei → Einrichtung statt Absturz; „Verbinden“ prüft Adresse und Token gegen `GET /api/snippets?pageSize=1`, bevor gespeichert wird.
- [ ] `HttpClient` ohne automatische Weiterleitung, 10 Sekunden Zeitlimit.
- [ ] Fenster, Einrichtung und Hinweis nach dem Mockup in Avalonia mit eigenen Stilen; Tests mit Avalonia.Headless für Öffnen, Klick auf ein Snippet, Fehleranzeige. Das Fenster schließt bei Fokusverlust und mit Escape.
- [ ] Eine Instanz: ein zweiter Start und `send` / `latest` reichen den Auftrag an die laufende App weiter (Named Pipe, nur für den eigenen Benutzer); läuft keine, wird sie gestartet.
- [ ] Commit.

### Task 4: Desktop-App, Betriebssysteme und Anleitung

**Files:** `src/Toolbox.Desktop/Platform/*`, `packaging/desktop.sh`, `docs/oberflaeche.md`, `docs/authelia.md` (Verweis), Spec-Status

**Interfaces – Consumes:** die vier Schnittstellen aus Task 3.

- [ ] Mac: Schlüsselbund über `SecItem*`, Tastenkürzel über `RegisterEventHotKey` (braucht keine Sonderrechte, erprobt), LaunchAgent, `LSUIElement`.
- [ ] Windows: `CredWrite`/`CredRead`, `RegisterHotKey` auf eigenem Nachrichten-Thread, `HKCU\…\Run`.
- [ ] Linux: `secret-tool` mit dem Token über stdin, `Supported = false` für Tastenkürzel, `~/.config/autostart`.
- [ ] Tests: Mac-Schlüsselbund und Tastenkürzel echt unter einem Testnamen, danach entfernt; belegtes Kürzel ergibt einen Hinweis. Windows und Linux: Umrechnung von Tasten und erzeugte Dateien; der Bau für `win-x64` und `linux-x64` läuft durch.
- [ ] `packaging/desktop.sh <osx-arm64|osx-x64|win-x64|linux-x64>` erzeugt nach `dist/` eine eigenständige App, auf dem Mac als `Toolbox.app` mit Ad-hoc-Signatur. `dist/` wird nicht eingecheckt.
- [ ] Auf dem Mac gegen eine laufende Toolbox prüfen: einrichten, senden, holen, Neustart der App behält die Anmeldung.
- [ ] `docs/oberflaeche.md`: bauen, einrichten, Token anlegen, Tastenkürzel, Linux-Befehle, was nicht ausprobiert ist.
- [ ] Commit.
