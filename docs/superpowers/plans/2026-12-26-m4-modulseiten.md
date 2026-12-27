# M4 Seiten der Module, JavaScript-SDK, Baukasten: Bauplan

> **Für Agenten:** Mit superpowers:subagent-driven-development oder superpowers:executing-plans Aufgabe für Aufgabe umsetzen. Schritte sind abhakbar.

**Ziel:** Ein installiertes Modul hat einen Eintrag in der Leiste und eine eigene Seite unter `/m/<id>`. Sie läuft abgeschottet und spricht über ein SDK mit der Toolbox.

**Aufbau:** Der Kern liefert die Dateien der Seite unter `/m-files/<ticket>/` aus, ohne Cookie und mit strenger CSP. `ModuleFrame.razor` zeigt sie in einem iframe. Daneben sitzt `frame.js`: Es nimmt Nachrichten des SDK an, prüft sie und führt sie mit der Sitzung des Nutzers aus. Dateien und Antworten
bleiben dabei in JavaScript, nur Bedienung und Meldungen gehen an Blazor.

**Technik:** .NET 11, ASP.NET Core Data Protection, Blazor WASM, JavaScript ohne Build-Schritt, xUnit v3, bUnit. Neu und nur für Tests: `Microsoft.Playwright` 1.66.1.

**Entwurf:** [Modul-Plattform](../specs/2026-12-25-modul-plattform-design.md), Abschnitt „Webseite“ und Punkt 3 von „Fertig, wenn“. Dieser Plan ist **PR 4 von 5**.

**Branch:** `feat/modul-seiten`, vom Stand von PR 3 abgezweigt. Gebaut und geöffnet wird erst, **nachdem PR 3 gemergt ist**; vorher `origin/main` hineinholen.

## Grenzen

- Texte deutsch, per Du. Warnungen sind Fehler. Das Repository ist öffentlich: keine echten Namen und Adressen, in Beispielen `example.com`.
- **Ohne Zutun ändert sich nichts.** Ohne installiertes Modul mit `page` sehen Leiste und Seiten aus wie heute. Die Seite „Snippets“ bleibt.
- Der iframe hat `sandbox="allow-scripts allow-downloads allow-forms"` und `allow="clipboard-write"`, nie `allow-same-origin`.
- **Das SDK ist kein Schutz.** Was `frame.js` nicht prüft, ist nicht geprüft. Ein Modul bekommt über den Rahmen nur seine eigene API und seine eigenen Dateien.
- Grenzen aus dem Entwurf: 30 MB je Anfrage, 4 Streams je Seite, 64 KB Einstellungen, 1 MB Entwurf, 10 Aktionen, Ticket höchstens 8 Stunden.
- Kein Node im Projekt und im Image. Playwright bringt für die Tests sein eigenes mit.
- **Nicht in diesem PR:** Snippets im Image und sein Umzug, `docs/modul-schreiben.md`, der Skill (PR 5); der Katalog; große Downloads am Rahmen vorbei; Uploads, die einen Seitenwechsel überstehen (beides braucht erst „Dateien“).
- Nie mergen, kein Auto-Merge.

## Abweichungen vom Entwurf

Noch freizugeben. Aufgabe 1 trägt sie in den Entwurf ein.

1. **Neues Testwerkzeug Playwright,** mit Chromium und WebKit, als eigenes Testprojekt und im CI. Die Sicherheit dieses PRs steckt in JavaScript, und bUnit führt keines aus. WebKit von Playwright ist nicht ganz Safari; deshalb kommen Safari im iPhone-Simulator und auf dem Mac dazu, siehe Aufgabe 1 und 8.
2. **`worker(path)` kann nur klassische Worker** aus einer Datei, ohne `import`. Worker mit `import` aus `blob:` scheitern laut Fehlerberichten in Chrome, wenn die Seite keine eigene Herkunft hat. Bibliotheken bündelt das Modul in eine Datei.
3. **CSP der Moduldateien nennt die Adresse der Toolbox ausgeschrieben,** zusätzlich zu `'self'`. Für abgeschottete iframes gab es in WebKit einen Fehler, bei dem `'self'` nichts erlaubte.
4. **Die leere Startseite („noch kein Modul da“) kommt mit PR 5.** Heute hat jeder Nutzer mindestens „Teilen“ und „Generatoren“, der Fall tritt also nicht ein.

**Festgelegt, wo der Entwurf es offen lässt:**

- `api.*` liefert bei Erfolg eine gewöhnliche `Response`, sonst eine `ToolboxError` mit `status` und `detail`.
- `copy` nimmt einen Text oder ein Versprechen darauf. Das SDK versucht es selbst, dann über den Rahmen. Den zweiten Knopf zeigt der Baukasten.
- Meldet das Modul selbst 401, fragt der Rahmen `/api/me`. Nur wenn auch das 401 sagt, ist die Sitzung zu Ende.
- Weiterleitungen in Antworten des Moduls folgt der Rahmen nicht. Sonst läse ein Modul mit `Location: /api/tokens` fremde Daten.
- Nach einem Update lädt die offene Seite nicht von selbst neu, es könnte Ungespeichertes darin stehen. Der Rahmen zeigt „Dieses Modul wurde aktualisiert“ mit „Neu laden“.
- Verlässt der Nutzer die Seite, brechen laufende Anfragen des Moduls ab.
- `style-src` erlaubt `'unsafe-inline'`: Viele Bibliotheken fügen Stile ein, und in der abgeschotteten Seite ist nichts damit zu gewinnen.
- Das Design ist immer „hell“, denn ein dunkles hat die Toolbox nicht. Die Schnittstelle kennt beides.

## Worauf beim Prüfen achten

1. Ein Pfad führt aus `/api/<id>/` hinaus: `../tokens`, `%2e%2e/`, `..%2ftokens`, `..%252f`, `\`, `//example.com`, `https:…`, die ID eines anderen Moduls mit gleichem Anfang (`wetter` und `wetter2`). Nichts davon verlässt den Browser (Aufgabe 5).
2. Das Modul antwortet mit einer Weiterleitung auf `/api/tokens`, auch beim Hochladen: Es bekommt einen Fehler, keine Daten (Aufgabe 5).
3. Das Modul antwortet selbst mit 401: keine Schleife aus Anmeldung und Neuladen (Aufgabe 5).
4. Ein Ticket nach Abmelden, Sperren, entzogenem Zugriff, Abschalten, Update und nach 8 Stunden: 404, auch für Dateien, die es noch gibt (Aufgabe 3).
5. Die Seite lädt sich selbst neu, wechselt zu einer zweiten eigenen Datei oder meldet sich zweimal; ein anderes Fenster schickt dieselbe Nachricht: Es gilt immer genau ein Kanal, nur der zuletzt vom eigenen iframe geöffnete (Aufgabe 5).
6. Der Nutzer wechselt während Upload und Stream zu einem anderen Modul und zurück: Nichts läuft weiter, und alle 4 Plätze sind wieder frei (Aufgabe 5).
7. Zwei Module und zwei Nutzer am selben Browser: Einstellungen und Entwürfe vermischen sich nie, auch nicht nach einer abgelaufenen Sitzung (Aufgabe 6).
8. Die Toolbox wurde aktualisiert, der Tab ist noch der alte: Statt still zu hängen steht dort „Lade die Seite neu“ (Aufgabe 5).

## Dateien

| Datei | Aufgabe |
|---|---|
| `src/Toolbox.Host/Pages/PageTickets.cs` neu | Tickets ausstellen und prüfen |
| `src/Toolbox.Host/Pages/PageEndpoints.cs` neu | `/m-files/…`, `/api/modules/{id}/page`, Kopfzeilen |
| `src/Toolbox.Host/Pages/v1/sdk.js`, `sdk.d.ts` neu | das SDK, in den Kern eingebettet |
| `src/Toolbox.Web/Pages/ModulePage.razor` neu | `/m/<id>`: Rahmen, Hinweis oder Fehler |
| `src/Toolbox.Web/Components/ModuleFrame.razor` neu | iframe, Aktionen, Hinweis nach Update |
| `src/Toolbox.Web/Components/LinkDialog.razor` neu | fragt vor externen Adressen |
| `src/Toolbox.Web/ModuleFrames.cs` neu | Aufrufe zwischen Blazor und `frame.js`, leert beim Abmelden |
| `src/Toolbox.Web/wwwroot/frame.js` neu | nimmt Nachrichten an, prüft sie, führt sie aus |
| `src/Toolbox.Kit/kit.css`, `kit.js` neu | der Baukasten, nur Dateien, kein Projekt |
| `tests/Toolbox.TestPackage/web/` | Testseite, die jede Funktion benutzt, und eine, die ausbrechen will |
| `tests/Toolbox.Browser.Tests/` neu | Tests in Chromium und WebKit |

Testbefehl: `dotnet build && dotnet test --no-build --project tests/<Projekt> --filter-class "*<Klasse>" | grep -v '^{'`

## Aufgabe 1: Ausprobieren, was Browser zulassen

Wegwerfcode im Scratchpad, nichts davon kommt ins Repository. Der Server lauscht nur auf `localhost`; das gilt in Safari als sicher und ist im Simulator erreichbar (ausprobiert mit iOS 27.3, samt Kopieren auf einer einfachen Seite ohne iframe). Xcode ist da, aber nicht ausgewählt: Befehle im Terminal brauchen
`DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer`.

**Dateien:** neu `docs/superpowers/specs/2026-12-26-modulseiten-versuch.md`; ändern der Entwurf

- [ ] Einen kleinen Server schreiben, der Rahmen und iframe mit genau den Kopfzeilen aus Aufgabe 3 ausliefert. Je Zeile der Tabelle ein Knopf, das Ergebnis steht sofort darunter, ein Knopf kopiert alles als Text.
- [ ] Selbst prüfen: Chrome, WebKit von Playwright und Safari im iPhone-Simulator.
- [ ] **Der Nutzer** öffnet dieselbe Seite einmal in Safari auf dem Mac, drückt die Knöpfe und schickt den Text; Safari auf dem Mac kann der Agent nicht bedienen. Danach den Server beenden.

| Frage | Geht es nicht, dann |
|---|---|
| Skript, `import`, Stil, Schrift laden mit `'self'`, mit ausgeschriebener Adresse, auch mit Pfad `/m-files/<ticket>/` | die engste Form, die überall geht |
| Kopieren im iframe: Text sofort, Text nach 1 Sekunde als Versprechen | über den Rahmen |
| Kopieren über den Rahmen, sofort und nach 1 Sekunde | zweiter Knopf im Baukasten |
| `Blob`, `File` und `ArrayBuffer` durch den Kanal, 30 MB | in Stücken |
| Fortschritt beim Hochladen, fortlaufende Antwort in Stücken | Entwurf ändern |
| klassischer Worker aus `blob:`, darin WebAssembly aus Bytes | WebAssembly nur auf der Seite, sonst Entwurf ändern |
| Datei herunterladen (`a[download]` mit `blob:`) | über den Rahmen speichern |
| Höhe, Scrollen und Tastatur in einem Textfeld auf dem iPhone, quer und hoch | Layout anpassen |

- [ ] Ergebnisse festhalten, auch Browserversionen und was nicht geprüft ist. Den Entwurf an den vier Abweichungen ändern.
- [ ] **Halt:** Kippt ein Ergebnis eine Funktion des Vertrags, erst die Änderung am Entwurf freigeben lassen. Kommt nur der Weg aus der rechten Spalte zum Zug, geht es ohne Rückfrage weiter.
- [ ] Commit: `docs: Versuch zu Modulseiten in Safari und Chrome`.

## Aufgabe 2: Reste aus PR 3

**Dateien:** ändern `Packages/{ImageUpdates,PackageUploads,PackageWriter}.cs`, `ModuleTexts.cs`; Tests `ImageUpdatesTests.cs`, `PackageEndpointsTests.cs`, `ModulesPageTests.cs`

- [ ] Tests, zuerst rot:
  - `Shutdown_cancels_an_image_update`: `ImageUpdates.StopAsync` und `ModuleInstaller.StopAsync` enden zusammen in unter 4 Sekunden, danach läuft die alte Version. Der Paketordner darf erst weg, wenn der Auftrag fertig ist.
  - `Dropped_upload_never_deletes_a_package_in_use`: nach `TryUse` lässt `Delete` mit der alten ID den Ordner stehen.
  - `Updating_a_disabled_module_does_not_say_it_runs`.
- [ ] Umsetzen. `PackageWriter` schreibt jede Datei mit `Flush(flushToDisk: true)`. Ob das nach einem Stromausfall hilft, prüft kein Test; gemessen wird, dass ein Paket mit 1.000 Dateien dadurch höchstens 2 Sekunden länger braucht, sonst bleibt es bei heute und steht weiter als offen im PR.
- [ ] Alle Tests grün. Commit: `fix: Kleinigkeiten beim Aktualisieren von Modulen`.

## Aufgabe 3: Tickets und Dateien im Kern

**Dateien:** neu `PageTickets.cs`, `PageEndpoints.cs`; ändern `Program.cs`, `Website.cs`, `AuthSetup.cs`, `UserSessions.cs`, `ModuleRoles.cs`, `CoreEndpoints.cs`, `src/Toolbox.Client/{Models,ToolboxClient,ToolboxJsonContext}.cs`; Test neu `ModulePageTests.cs`, erweitern `WebsiteTests.cs`

**Liefert:**

```csharp
/// Gilt für einen Nutzer, seine Sitzung und genau ein installiertes Paket. Verschlüsselt, nirgends gespeichert.
public sealed class PageTickets
{
    public string Create(ClaimsPrincipal session, InstalledModule module);
    public Task<InstalledModule?> FindAsync(string ticket, CancellationToken ct);   // null: gilt nicht oder nicht mehr
}
// ModuleRoles: public Task<IReadOnlyList<string>> OfAsync(ClaimsPrincipal user, InstalledModule module, CancellationToken ct)

// Toolbox.Client
public sealed record ModuleInfo(string Id, bool Active, string? Error = null, string? Name = null, bool HasPage = false, string? Version = null);
public sealed record ModulePage(string Name, string Version, string Url, Guid UserId, string UserName, IReadOnlyList<string> Roles);
Task<ModulePage> GetModulePageAsync(string id, CancellationToken ct);
```

| Route | Wer | Antwort |
|---|---|---|
| `GET /api/modules` | wie heute | für Sitzungen zusätzlich `name`, `hasPage`, `version` |
| `GET /api/modules/{id}/page` | Sitzung mit Zugriff auf das Modul | `ModulePage`, `url` ist `/m-files/<ticket>/<startdatei>` |
| `GET, HEAD /m-files/{ticket}/{**path}` | ohne Anmeldung, das Ticket genügt | Datei aus dem Ordner von `page` |
| `GET /m-files/{ticket}/_toolbox/v1/{sdk.js,sdk.d.ts}` | ebenso | das SDK |
| `GET, HEAD /m/{id}`, `/m/{id}/{**path}` | Sitzung | `index.html` der Webseite |

- Im Ticket stehen Modul, Paketordner, Nutzer, Stempel und Anmeldezeit der Sitzung und das Ende nach 8 Stunden (`TimeProvider`). Bei jeder Datei prüft der Kern Sitzung, Zugriff und dass der Paketordner der aktuelle ist. Jeder Fehler ist ein leeres 404.
- Kopfzeilen, `<adresse>` ist Schema und Host der Anfrage; die genaue Form der Quellen kommt aus Aufgabe 1:

```text
Content-Security-Policy: sandbox allow-scripts allow-downloads allow-forms; default-src 'none';
  script-src 'self' <adresse> 'wasm-unsafe-eval'; style-src 'self' <adresse> 'unsafe-inline';
  img-src 'self' <adresse> data: blob:; media-src 'self' <adresse> data: blob:; font-src 'self' <adresse> data:;
  worker-src blob:; connect-src 'none'; webrtc 'block'; form-action 'none'; base-uri 'none'; frame-ancestors 'self' <adresse>
Access-Control-Allow-Origin: *
Cache-Control: private, max-age=28800
X-Content-Type-Options: nosniff
Referrer-Policy: no-referrer
```

- Die CSP der Webseite bekommt `frame-src 'self'`, alles andere daran bleibt. Moduldateien verlängern die Sitzung nicht und setzen kein Cookie.

- [ ] Tests, zuerst rot: `Files_come_without_a_cookie`, `Sdk_lies_next_to_the_page`, `Every_answer_has_the_strict_headers` (auch 404 und 304), `Ticket_ends_with_the_session` (abmelden, sperren, nach 8 Stunden), `Ticket_ends_with_the_access` (entzogen, abgeschaltet, entfernt), `Ticket_ends_with_an_update`,
      `Ticket_is_only_for_its_module`, `Changed_ticket_is_404`, `Only_files_next_to_the_page` (`../module.json`, `..%2fmodule.json`, die DLL, `bin/`, Ordner ohne Datei), `Page_needs_a_session_and_access` (Token 403, ohne Zugriff 403, ohne `page` 404), `Modules_without_a_process_have_a_page_too`,
      `Module_addresses_return_the_website` (`/m/neu/a/b.c`), `Public_and_agent_port_have_no_module_files`, `Tokens_still_see_only_id_and_active`.
- [ ] Umsetzen. Alle Tests grün. Commit: `feat: Dateien von Modulseiten ausliefern`.

## Aufgabe 4: Eintrag in der Leiste und Rahmen

**Dateien:** neu `ModulePage.razor`, `ModuleFrame.razor`, `ModuleFrames.cs`, `frame.js` (nur anzeigen), `tests/Toolbox.Browser.Tests/`; ändern `Rights.cs`, `Navigation.cs`, `MainLayout.razor`, `MainLayout.razor.css`, `ModuleHint.razor`, `Tokens.razor`, `index.html`, `Directory.Packages.props`, `Toolbox.slnx`, `.github/workflows/toolbox.yml`;
Test neu `ModuleFrameTests.cs`, erweitern `MainLayoutTests.cs`

- Reihenfolge der Leiste: die bisherigen Bereiche, dann Module mit Seite nach Namen, unten wie heute „Tokens“ und „Module“. Nach Installieren, Abschalten und Entfernen stimmt sie ohne Neuladen.
- Der iframe hat den Namen des Moduls als `title` und füllt den Platz neben der Leiste, auf schmalen Fenstern unter ihr. Es gibt dort nur eine Bildlaufleiste, die des Moduls.
- **Fokus:** Auf dieser Seite hat der Rahmen keine `h1`, sonst holte Blazor bei jedem `navigate` des Moduls den Fokus aus dem iframe. Kommt der Nutzer über die Leiste, geht der Fokus in den iframe.
- Unterseiten wechseln, ohne den iframe neu zu bauen. Ein anderes Modul bekommt einen neuen (`@key`).
- Kommt der Tab zurück, lädt `Rights` neu. Hat das Modul eine andere Version, erscheint der Hinweis; ist es weg, der bekannte `ModuleHint`.
- **Browser-Tests:** `ToolboxFactory` und die Helfer sind aus `Toolbox.Tests` eingebunden (`Compile Include`, `Link`). Der Kern läuft mit `UseKestrel` an einem freien Port, mit HTTPS und einem Zertifikat aus dem Test, denn WebKit nimmt Cookies mit `Secure` sonst nicht an. Jeder Test läuft in beiden Browsern.
  Fehlt der Browser, wird übersprungen und der Befehl zum Installieren genannt; mit `CI=true` ist es ein Fehler. Das CI installiert mit `pwsh …/playwright.ps1 install --with-deps chromium webkit`.

- [ ] bUnit, zuerst rot: `Modules_with_a_page_are_in_the_bar_by_name`, `Module_without_a_page_is_not`, `Bar_changes_after_an_installation`, `Unknown_module_shows_the_hint`, `Subpage_keeps_the_frame`, `Update_offers_to_reload_but_does_not`, `Names_are_shown_as_text`.
- [ ] Browser, zuerst rot: `Page_loads_script_module_style_and_font`, `Reload_and_back_work_on_subpages`, `Focus_moves_into_the_module`, `Frame_fills_the_window` (1280 und 390 px, kein waagerechtes Scrollen).
- [ ] Umsetzen. Alle Tests grün. Commit: `feat: Modulseiten im Rahmen anzeigen`.

## Aufgabe 5: Kanal, API, Dateien, Worker

**Dateien:** neu `sdk.js`, `sdk.d.ts`; ändern `frame.js`, `ModuleFrame.razor`, `Session.cs`, `Toolbox.TestPackage/{ProbeModule.cs,web/*}`; Test neu `Toolbox.Browser.Tests/{SdkApiTests,EscapeTests}.cs`

**Liefert** (`sdk.d.ts`, Teil 1):

```ts
export class ToolboxError extends Error { status: number; detail: string; retryAfter?: number }   // status 0: keine Verbindung
export interface RequestOptions { headers?: { "Content-Type"?: string; Accept?: string }; signal?: AbortSignal }
type Body = string | Blob | ArrayBuffer | object;             // ein gewöhnliches Objekt geht als JSON
export const api: {
  get(path: string, options?: RequestOptions): Promise<Response>;
  delete(path: string, options?: RequestOptions): Promise<Response>;
  post(path: string, body?: Body, options?: RequestOptions): Promise<Response>;   // ebenso put, patch
  upload(path: string, file: Blob, options?: RequestOptions & { onProgress?(sent: number, total: number): void }): Promise<Response>;
  stream(path: string, options?: RequestOptions): Promise<Response>;              // body kommt Stück für Stück
};
export function file(path: string): Promise<ArrayBuffer>;
export function worker(path: string): Promise<Worker>;
```

- **Anmelden:** Das SDK schickt `{ toolbox: "hello", protocol: 1 }` an `parent`. Der Rahmen nimmt es nur an, wenn `event.source` das Fenster seines iframes ist, schließt den alten Kanal samt allem, was darüber lief, und schickt einen neuen Port. Kennt er das Protokoll nicht, zeigt er „Die Toolbox wurde aktualisiert. Lade die Seite neu.“.
  Danach zählt nur noch der Port.
- **Pfade:** `resolve(base, path)` in `frame.js` löst gegen `/api/<id>/` auf und verlangt danach gleiche Herkunft und diesen Anfang mit Schrägstrich. Dann dekodiert es den Pfad, bis er sich nicht mehr ändert, höchstens fünfmal, und lehnt ihn ab, wenn ein Teil zwischen `/` oder `\` `.` oder `..` ist: Manche Proxys lösen
  `%2f` auf. Dieselbe Funktion dient `file` mit `/m-files/<ticket>/`.
- **Anfragen:** Methode, Pfad, Kopfzeilen und Body prüft der Rahmen selbst; unbekannte Felder sind ein Fehler. `fetch` mit `redirect: "manual"`, eine Weiterleitung wird `ToolboxError` 502. `XMLHttpRequest` folgt ihr immer, dort muss `responseURL` die angefragte Adresse sein. Zurück gehen Status, Inhalt und nur
  `Content-Type`, `Content-Disposition`, `Content-Language`, `ETag`, `Last-Modified` und `Retry-After`. Höchstens 32 Anfragen zugleich, weitere warten.
- **Stream:** Der Rahmen liest das nächste Stück erst, wenn das SDK danach fragt. Bricht die Antwort ab, scheitert das Lesen, statt still zu enden.
- **Sitzung zu Ende:** `Session` bekommt `public Task<string?> SignInAgainAsync()` und führt wie heute zur Anmeldung und zurück auf dieselbe Unterseite. Bis dahin bleibt das Versprechen im Modul offen.
- **Worker:** `file(path)`, daraus ein `Blob`, daraus ein klassischer Worker. Die Adresse gibt das SDK erst nach `terminate()` frei, sonst brechen Zugriffe in WebKit ab.

- [ ] Browser, zuerst rot, `SdkApiTests`: `Every_method_reaches_the_own_api`, `Failure_carries_status_and_detail`, `Upload_reports_progress`, `Over_30_MB_is_refused`, `Stream_arrives_in_pieces`, `Fifth_stream_is_refused`, `Abort_reaches_the_module`, `Leaving_the_page_ends_everything` (`ProbeCounts.Cancelled`, danach gehen
      wieder 4 Streams), `Expired_session_leads_to_login_and_back`, `Own_401_does_not`, `File_worker_and_webassembly`, `Old_tab_after_an_update_says_so`.
- [ ] Browser, zuerst rot, `EscapeTests`, von `web/angriff.html` aus: Cookie, `localStorage`, `parent.document`, `fetch` auf `/api/me`, Laden von außen (Bild, Skript, Stil, Schrift), Wegnavigieren zu einer fremden Adresse und zu `/tokens`, `top.location`, neues Fenster, Formular, Einbetten einer zweiten Seite: alles gesperrt. Jeder
      Pfad aus Punkt 1 unter „Worauf beim Prüfen achten“, einmal über das SDK und einmal als selbst gebaute Nachricht; der Test zählt am Kern, dass keine Anfrage ankam. `Redirect_to_the_core_gives_nothing` für `fetch` und Upload. `Second_hello_closes_the_first_channel`, `Hello_from_another_window_is_ignored`,
      `Opened_in_a_tab_it_has_no_session`, `Html_from_the_own_api_runs_no_script`. Werte mit falschem Typ, `__proto__` und unbekannte Funktionen: klarer Fehler, der Kanal lebt weiter.
- [ ] Umsetzen. Jede Prüfung in `frame.js` einmal ausbauen und sehen, dass ein Test rot wird. Commit: `feat: SDK für Modulseiten, API und Dateien`.

## Aufgabe 6: Bedienung, Einstellungen, Entwurf

**Dateien:** neu `LinkDialog.razor`; ändern `sdk.js`, `sdk.d.ts`, `frame.js`, `ModuleFrame.razor`, `ModuleFrames.cs`, `Session.cs`; Test neu `Toolbox.Browser.Tests/SdkFrameTests.cs`, erweitern `ModuleFrameTests.cs`

**Liefert** (`sdk.d.ts`, Teil 2):

```ts
export const user: Promise<{ name: string; roles: string[] }>;
export function navigate(path: string, options?: { replace?: boolean }): Promise<void>;
export function on(event: "navigate", handler: (path: string) => void): () => void;      // gibt das Abmelden zurück
export function on(event: "theme", handler: (theme: Theme) => void): () => void;
export interface Theme { mode: "light" | "dark"; colors: Record<"background" | "surface" | "text" | "muted" | "accent" | "danger", string> }
export function openLink(url: string): Promise<boolean>;                                  // false: abgelehnt
export const storage: { get(key: string): Promise<unknown>; set(key: string, value: unknown): Promise<void>; remove(key: string): Promise<void> };
export const draft: { get(): Promise<string>; set(text: string): Promise<void> };
export function copy(text: string | Promise<string>): Promise<void>;
export function announce(text: string): void;
export const actions: { register(id: string, name: string, run: () => unknown): () => void };
```

| Funktion | Der Rahmen |
|---|---|
| `navigate` | Pfad mit Abfrage, ohne `#`, höchstens 1.000 Zeichen, aufgelöst unter `/m/<id>/`. Wechselt über den Router und meldet danach `on("navigate")`, auch für eigene Aufrufe: So hat das Modul nur eine Stelle, die Unterseiten zeigt |
| `on` | wer sich später anmeldet, bekommt den letzten Stand sofort. Das SDK setzt die Farben zusätzlich als `--toolbox-background` usw. |
| `openLink` | nur `http` und `https`, ohne Nutzername in der Adresse, höchstens 2.000 Zeichen. Zeigt die Adresse, wie der Browser sie liest (Umlaut-Domains also als `xn--…`). „Öffnen“ ist ein Link mit `target="_blank" rel="noopener noreferrer"`. Ein Dialog zugleich |
| `storage` | `localStorage`, Schlüssel `toolbox-modul:<nutzer>:<id>`, JSON, zusammen 64 KB. Darüber ein Fehler, das Alte bleibt |
| `draft` | je Modul einer, höchstens 1 MB, im Speicher des Tabs. Vor der Anmeldung schreibt `Session` alle mit der ID des Nutzers in `sessionStorage`; passt es nicht hinein, bleibt die Seite stehen wie heute. Beim Abmelden sind sie weg |
| `copy` | erst im iframe, dann `writeText` im Rahmen; beides nicht: `ToolboxError` |
| `announce` | höchstens 200 Zeichen, an `Session.Announce` |
| `actions` | höchstens 10, Name höchstens 40 Zeichen, als Text. Der Knopf ist gesperrt, bis `run` fertig ist, höchstens 30 Sekunden |

- [ ] Browser, zuerst rot: `Navigate_changes_the_address_without_reloading`, `Back_and_reload_restore_the_subpage`, `Navigate_cannot_leave_the_module` (die Pfade aus Aufgabe 5), `Link_is_shown_before_it_opens`, `Bad_links_are_refused` (`javascript:`, `data:`, `https://a@example.com`), `Settings_belong_to_module_and_user`,
      `Settings_over_64_KB_are_refused`, `Draft_survives_a_page_change_and_a_new_login`, `Draft_is_gone_after_logout`, `Draft_of_another_user_is_not_shown`, `Copy_works_after_loading_the_text` (Chromium), `Actions_are_buttons_and_disappear_with_the_page`, `Theme_and_user_arrive_at_the_start`.
- [ ] bUnit: Dialog und Aktionen zeigen `<script>` und Umkehrzeichen als Text (`<bdi>`), Escape schließt, der Fokus kehrt zurück.
- [ ] Umsetzen. Alle Tests grün. Commit: `feat: SDK für Modulseiten, Bedienung und Einstellungen`.

## Aufgabe 7: Baukasten und Testseite

**Dateien:** neu `src/Toolbox.Kit/kit.css`, `kit.js`; ändern `Toolbox.TestPackage.csproj`, `web/index.html`, `web/probe.js`; Test neu `Toolbox.Browser.Tests/KitTests.cs`

**Liefert:** Klassen in `kit.css` für Knopf, Feld, Liste, Meldung und Rückfrage, Farben aus `--toolbox-*` mit den heutigen als Vorgabe. Dazu:

```js
export function el(tag, attributes, ...children)            // Text wird immer Text, "on…" nur als Funktion, kein innerHTML
export function copyButton(read, { label })                 // read: () => Promise<string>; klappt es nicht, erscheinen Text und zweiter Knopf
export function confirmButton(label, question, run)         // fragt an Ort und Stelle, wie ConfirmButton.razor
export function message(text, { error })                    // sichtbar und über announce
```

- Ein Paket nimmt ihn mit `<None Include="…/Toolbox.Kit/*" Link="web/kit/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />` als eigene Kopie mit.
- Die Testseite ist mit dem Baukasten gebaut: Notizen anlegen, kopieren, löschen, und für jede Funktion des SDK ein Knopf mit Ergebnis. Sie dient auch der Abnahme in Safari.

- [ ] Browser, zuerst rot: `Text_never_becomes_markup`, `Copy_button_shows_the_text_when_copying_fails`, `Confirm_needs_a_second_click_and_escape_cancels`, `Kit_is_usable_with_the_keyboard`.
- [ ] Umsetzen. Die Testseite neben „Snippets“ ansehen: 1280 und 390 px, gleiche Abstände, Farben und Fokus. Commit: `feat: Baukasten für Modulseiten`.

## Aufgabe 8: Doku und Abnahme

**Dateien:** ändern `docs/modul-vertrag.md`, `docs/oberflaeche.md`, `docs/authelia.md`, `.github/module-testen.py`

- [ ] `docs/modul-vertrag.md`: Abschnitt „Webseite“ mit kleinstem lauffähigen Beispiel (einmal genau so gebaut und installiert), allen Funktionen, Grenzen, was die CSP verbietet, Kopieren in Safari, Baukasten einbinden. Offen bleibt: Eine Seite kann Prozessor belasten, und kleine Datenmengen kann sie womöglich über Namensauflösung hinausschicken.
      „Vorläufig“ bleibt bis PR 5 stehen, dort zeigt Snippets, ob etwas fehlt.
- [ ] `docs/oberflaeche.md`: Module in der Leiste, Hinweis nach Update, externe Links. `docs/authelia.md`: Der Proxy darf `/m-files/` nicht gesondert behandeln und keine eigene CSP setzen.
- [ ] `module-testen.py`: Im echten Image die Seite des installierten Testmoduls über ihr Ticket laden, Kopfzeilen prüfen, nach dem Update ist das alte Ticket 404.
- [ ] Ganze Suite in Release, `image-testen.sh`, `module-testen.py`, `startpaket-testen.py` grün.
- [ ] **Messen:** Leerlauf ohne Pakete gegen das Image von `main`, je 24 Starts. Start der Webseite ohne Module: höchstens eine kleine Datei (`frame.js`) mehr.
- [ ] **Von Hand:** in Chrome mit Tastatur, 1280 und 390 px. Dasselbe in Safari im iPhone-Simulator, hoch und quer, mit Tastatur in einem Textfeld. Die Anmeldung braucht dort HTTPS: dafür einen eigenen Simulator anlegen, ihm das Testzertifikat geben und ihn danach löschen.
- [ ] **Der Nutzer** drückt die Knöpfe der Testseite in Safari auf dem Mac. Ein echtes iPhone ist damit nicht geprüft; das steht im PR.
- [ ] Commit: `docs: Webseite eines Moduls`. Pushen und PR gegen `main` öffnen. In der Beschreibung stehen Abweichungen, Messwerte und was nicht geprüft wurde. Nicht mergen.

## Was danach noch fehlt

Von „Fertig, wenn“ deckt dieser PR Punkt 3 ab. Danach fehlt noch PR 5: Snippets zieht um, samt Daten, neuer Seite, `docs/modul-schreiben.md` und Skill. Die eingebettete Ansicht der Claude-App lud im ersten Versuch Stil und Skript im iframe nicht; geprüft wird deshalb in echten Browsern.
