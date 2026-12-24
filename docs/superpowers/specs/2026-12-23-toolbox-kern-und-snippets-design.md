# Toolbox: Kern und Snippets (Version 1)

Stand: 2026-12-23 · Status: umgesetzt · "Toolbox" ist ein Arbeitsname

Mit **[Vorschlag]** markierte Punkte sind noch nicht besprochen.

## Zweck

Ein selbst gehosteter Werkzeugkasten für das Homelab: kleine Dienste, die auch von
der Arbeit aus nutzbar sind, ohne Daten fremden Webdiensten anzuvertrauen. Neue
Werkzeuge sollen als Modul dazukommen, ohne dass der Kern geändert wird.

**Version 1 liefert:** Kern, Modul-Lader, Anmeldung über Authelia, API-Tokens und
das Modul Snippets. Alles nur als API.

**Nicht in Version 1:** Frontend, Dateiablage, Secrets, Konvertierung, Ping, DNS.
Jedes davon bekommt einen eigenen kurzen Entwurf.

**Nie geplant:** Mandanten, Rollenmodell, Registrierung, Marktplatz für fremde Module.

## Ansätze

| Thema | Gewählt | Verworfen |
|---|---|---|
| Aufbau | ein Prozess mit Modulen: wenig Overhead, ein Container | ein Container je Dienst: stärker isoliert, aber mehr Aufwand und RAM |
| Module laden | Ordner beim Start über `AssemblyLoadContext` | MEF: zweites Composition-Modell neben ASP.NET Core; fest einkompiliert: nicht nachladbar |
| Login | Authelia über OIDC | Eigenbau: sicherheitskritischer Code in eigener Pflege |
| Sprache | C# / .NET 11 | Go, Python |

Bewusst akzeptiert: Module sind nicht hart isoliert. Ein Absturz in nativem Code oder
zu hoher Speicherverbrauch trifft alle, und Modulcode läuft mit vollen Rechten des Kerns.

## Aufbau

```
src/
  Toolbox.Abstractions/      Vertrag zwischen Kern und Modulen
  Toolbox.Host/              Kern: ASP.NET Core
  Modules/Toolbox.Snippets/
tests/
```

Im Container:

```
/app/modules/<id>/     mitgelieferte Module
/modules/<id>/         optional nachgelegte Module, nur lesend eingebunden
/data/toolbox.db       SQLite
/data/keys/            Schlüssel für Sitzungs-Cookies
/data/backups/
```

## Modulvertrag

```csharp
public interface IModule
{
    string Id { get; }   // "snippets" → /api/snippets
    void ConfigureServices(IServiceCollection services, IConfiguration config);
    void MapEndpoints(RouteGroupBuilder group);
    void MapTools(ModuleTools tools);   // seit „MCP je Modul“
}
```

Dazu stellt `Toolbox.Abstractions` bereit:

- `ICurrentUser`: ID und Name des angemeldeten Nutzers
- `AddModuleDbContext<T>(moduleId)`: bindet den `DbContext` des Moduls an die zentrale Datenbank
- `ICleanupTask`: regelmäßige Aufräumarbeit, die der Kern stündlich ausführt

Regeln:

- Jedes Modul liegt in einem eigenen Ordner und bekommt einen eigenen `AssemblyLoadContext`.
- `Toolbox.Abstractions`, ASP.NET Core und EF Core kommen immer aus dem Kern. Andere
  Bibliotheken darf jedes Modul in eigener Version mitbringen.
- `Modules:Enabled` legt fest, welche Module laden. Leer bedeutet alle.
- Module verwenden kein `AllowAnonymous`. Der Kern prüft das beim Start und lädt ein
  solches Modul nicht.
- Kann ein Modul nicht geladen, konfiguriert oder migriert werden, wird es mit
  Fehlermeldung übersprungen. Der Rest startet, `/health` meldet "degraded".
- Eine doppelte Modul-ID ist ein Konfigurationsfehler und bricht den Start ab.
- Module rufen sich nicht gegenseitig auf.
- Hintergrundarbeit läuft nur über `ICleanupTask`, mit 10 Minuten Zeitlimit. Module mit
  `IHostedService` werden abgelehnt, weil ein Absturz darin den ganzen Dienst beenden würde.
- Namen von Endpunkten sind über alle Module eindeutig. `me`, `modules`, `tokens` und `core`
  sind als Modul-ID reserviert.

## Datenbank

- Eine SQLite-Datei im WAL-Modus, Zugriff über EF Core.
- Jedes Modul hat eigenen `DbContext`, eigene Migrationen, eine eigene
  Migrationstabelle und das Tabellenpräfix `<id>_`.
- Module greifen nur auf eigene Tabellen zu und speichern die Nutzer-ID ohne
  Fremdschlüssel auf Tabellen des Kerns.
- Migrationen laufen beim Start. Stehen welche an, wird vorher gesichert.
- **[Vorschlag]** Tägliche Sicherung nach `/data/backups`, die letzten 7 bleiben.
- Die Tabellen eines entfernten Moduls bleiben erhalten.

## Anmeldung

**Browser:** OIDC Authorization Code Flow mit PKCE gegen Authelia, danach ein
Sitzungs-Cookie der Toolbox (`HttpOnly`, `Secure`, `SameSite=Lax`).
**[Vorschlag]** Die Sitzung endet nach 8 Stunden ohne Nutzung, spätestens 7 Tage nach dem Login.

- Der Authelia-Client verwendet die Policy `two_factor`.
- Ein Nutzer entsteht in der Toolbox beim ersten Login, erkannt an Issuer und Subject.
- Schreibende Anfragen mit Cookie werden abgelehnt, wenn sie von einer fremden
  Herkunft stammen.
- Abmelden beendet alle Sitzungen des Nutzers, auch die kopierter Cookies. Tokens bleiben gültig.
- Alle Cookies, auch die der laufenden Anmeldung, tragen das Präfix `__Host-`.
- `/login` und `/signin-oidc` nehmen zusammen höchstens 20 Anfragen je Absender und Minute an,
  sonst 429. Ein Absender ist eine IPv4-Adresse oder ein IPv6-Netz /64.

**Skripte:** API-Token als `Authorization: Bearer tbx_…`

- zufällig erzeugt, nur einmal angezeigt, nur als Hash gespeichert
- gilt für ausgewählte Module und ist widerrufbar
- **[Vorschlag]** Ablauf nach 90 Tagen, höchstens nach einem Jahr
- Tokens lassen sich nur mit Browser-Sitzung verwalten, nicht mit einem Token
- Der Name hat höchstens 100 Zeichen.

**Zugang entziehen:** Tokens gelten unabhängig von Authelia weiter. Deshalb gibt es im
Container den Befehl `toolbox user disable <name|id>`, der Sitzungen und Tokens sofort sperrt.
`toolbox user enable <name|id>` hebt die Sperre auf, alte Sitzungen und Tokens bleiben ungültig.

**Zweiter Faktor:** Passwort plus TOTP, eingerichtet in Authelia. Passkeys sind nicht Teil
von Version 1. Sie ließen sich später in Authelia aktivieren, ohne die Toolbox zu ändern.

## API des Kerns

| Route | Zweck |
|---|---|
| `GET /health` | Zustand, ohne Login, ohne Details |
| `GET /login`, `POST /logout` | Anmeldung über Authelia, Abmeldung |
| `GET /docs` | OpenAPI-Testseite, nur mit Login, nicht in fremde Seiten einbettbar |
| `GET /api/me` | aktueller Nutzer |
| `GET /api/modules` | geladene und fehlgeschlagene Module; Fehlertexte nur mit Sitzung |
| `GET, POST /api/tokens`, `DELETE /api/tokens/{id}` | API-Tokens |

Ohne Anmeldung antwortet `/api` mit 401. `/docs` leitet zum Login weiter. Fehler kommen
einheitlich als Problem Details (RFC 9457). Fehlgeschlagene Token-Anmeldungen werden je
IP-Adresse begrenzt.

## Modul Snippets

Ein Snippet hat Inhalt, optionalen Titel, Erstellzeit, Ablaufzeit und "angepinnt".
Es gehört genau einem Nutzer. Fremde Snippets liefern 404.

| Route | Zweck |
|---|---|
| `POST /api/snippets` | anlegen, als JSON oder direkt als `text/plain` |
| `GET /api/snippets` | Liste, neueste zuerst, seitenweise |
| `GET /api/snippets/latest/raw` | Inhalt des neuesten Snippets |
| `GET /api/snippets/{id}` und `/{id}/raw` | einzelnes Snippet |
| `PATCH /api/snippets/{id}` | Titel, Ablauf oder Pin ändern |
| `DELETE /api/snippets/{id}` | löschen |

- Ablauf nach 7 Tagen, angepinnte Snippets laufen nicht ab. Abgelaufene sind sofort
  unsichtbar und werden beim nächsten Aufräumen gelöscht.
- Wird ein Pin entfernt, beginnen die 7 Tage neu.
- **[Vorschlag]** Höchstens 1 MB Text je Snippet, sonst 413. Titel höchstens 200 Zeichen, sonst 400.
- Je Nutzer höchstens 1.000 Snippets und zusammen 100 MiB Inhalt, sonst 409. Gezählt wird alles
  Gespeicherte; reicht der Platz nicht, löscht die Toolbox zuerst die abgelaufenen des Nutzers.
- `raw` liefert immer `text/plain` mit `nosniff`, damit eingefügtes HTML nie ausgeführt wird.

```bash
pbpaste | curl --data-binary @- -H "Content-Type: text/plain" \
  -H "Authorization: Bearer $TBX_TOKEN" https://toolbox.example.com/api/snippets
curl -H "Authorization: Bearer $TBX_TOKEN" https://toolbox.example.com/api/snippets/latest/raw
```

Snippets liegen unverschlüsselt in der Datenbank, und Cloudflare kann den Verkehr am
Proxy mitlesen. Passwörter gehören deshalb in das spätere Secrets-Modul.

## Betrieb

- Ein Container ohne Root-Rechte, erreichbar über Reverse Proxy und Cloudflare. Ohne
  Capabilities, mit schreibgeschütztem Dateisystem und Grenzen für Speicher, Prozesse und Logs.
- Authelia muss für Anmeldungen von außen ebenfalls von außen erreichbar sein.
- Weitergeleitete Header werden nur von konfigurierten Proxys akzeptiert.
- Konfiguration über Umgebungsvariablen. Das OIDC-Secret kann aus einer Datei kommen.
- Logs gehen als JSON nach stdout, ohne Inhalte und Tokens.

## Fertig, wenn

1. Login mit zwei Faktoren funktioniert und `/docs` danach nutzbar ist.
2. Ein Snippet per `curl` angelegt und auf einem zweiten Rechner abgeholt werden kann.
3. Ein Testmodul nach Ablegen und Neustart unter `/api/<id>` erscheint, mit Login-Pflicht.
4. Ein defektes Modul den Start der übrigen nicht verhindert.
5. Ein Nutzer weder Snippets noch Tokens eines anderen sieht.
6. Ein Token für ein Modul an einem anderen mit 403 scheitert.
7. Daten und Sitzungen einen Neustart des Containers überstehen.

Automatisierte Tests decken 2 bis 7 gegen echtes SQLite ab. Der Login mit Authelia wird
zusätzlich von Hand geprüft.

## Bleibt der Umsetzung überlassen

Konkrete Bibliotheken für OpenAPI-Oberfläche und Tests, Tabellendetails, Seitengröße
der Liste und genaue Werte der Rate-Limits.
