---
name: neues-modul
description: Verwenden, wenn in der Toolbox (Toolbox.slnx, src/Packages) ein neues Modul, ein neuer Dienst oder ein neues Werkzeug unter /api/<id> entstehen soll, wenn ein Modul neue Routen, Funktionen, eine andere Webseite oder MCP-Werkzeuge für KI-Agenten bekommt, z. B. Dateiablage, Secrets, Konverter, Ping oder DNS, oder wenn ein Modul eine EF-Migration braucht, nicht startet oder in Tests mit 404 antwortet.
---

# Neues Modul

Ein Modul ist ein eigenes Programm unter `src/Packages`, mit eigener Webseite und eigener Datenbank. Ein Skript legt Projekt,
Seite und Tests an und trägt das Modul in `Toolbox.slnx` ein; Tests und Image finden es von selbst. Danach bleibt nur das
Fachliche. `Toolbox.Snippets`, den Kern und das Skript musst du dafür nicht lesen: das Gerüst folgt schon ihrem Muster.
Ausführlich steht alles in `docs/modul-schreiben.md`, die Funktionen für die Seite in `docs/modul-vertrag.md` unter „Webseite“;
lies dort nur den Abschnitt, den du brauchst.

## Vorher klären

Was aus der Anfrage nicht hervorgeht, selbst sinnvoll festlegen und am Ende nennen. Nur fragen, wenn die
Antwort das Modul grundlegend ändert.

- **Name:** Die ID ist der Modulname in Kleinbuchstaben (`Links` → `links`).
- **Speichert es etwas?** Dann hat es einen Eintrag (Einzahl, `Link`), sonst keine Datenbank.
- **Läuft etwas ab?** Dann Aufräumaufgabe, siehe unten.
- **Was sollen KI-Agenten damit tun?** Gehört bei jedem Modul und jeder neuen Funktion dazu, siehe unten.
- **Braucht es das Netz?** Dann `"rights": ["network"]` in `module.json`, sonst scheitert jede Verbindung.
- **Dürfen Nutzer darin Verschiedenes?** Dann [Rollen](../../../docs/modul-vertrag.md#rollen) in `module.json`, geprüft mit
  `user.HasRole("bearbeiten")`.
- **Soll etwas ohne Anmeldung erreichbar sein?** Dann `"rights": ["public"]` und die Routen unter `public` in `module.json`, siehe
  [Öffentliche Routen](../../../docs/modul-schreiben.md#öffentliche-routen).
- **Rechnet es viel oder gibt es fremde Dateien an eine Bibliothek in C?** Dann die Route unter `heavy`, siehe unten.
- **Gehört es zur Toolbox?** Alles unter `src/Packages` kommt ins Image und in den Katalog. Für ein eigenes Modul, das nur als Paket
  hochgeladen wird oder aus einem fremden Repository kommt, siehe „Ausliefern“ in `docs/modul-schreiben.md`.

## Englisch zuerst, Deutsch dazu

Alles, was Nutzer lesen, steht auf Englisch im Code und auf Deutsch daneben. Was der Client bevorzugt, bekommt er; das Gerüst
bringt das schon mit.

| Wo | Englisch | Deutsch |
|---|---|---|
| C# | `T($"At most {Max} entries.")`, das `$` immer | `de.json` im Projekt: `"At most {0} entries.": "Höchstens {0} Einträge."` |
| Seite | `t('Delete')` in Skripten, `data-t` in `index.html` | `web/texte.js` |
| `module.json` | `name`, `description`, Rollen | `translations` |
| Werkzeuge für Agenten, Log | nur Englisch | |

`T` ergibt einen `Text`. Er passt in `RejectedException`, JSON und Werkzeuge; für `string` braucht es `.ToString()`. Fehlende und
überflüssige Übersetzungen findet `TranslationTests`. Kommentare, Tests und Commits bleiben deutsch wie bisher.

## MCP immer mitdenken

Der **Kern** ist der MCP-Server: eine Adresse (`/mcp`), dazu Port, erlaubte Adressen, Tokens, Rechte, Fehlertexte und
Protokoll. Ein Modul **hängt nur Werkzeuge ein**, in `MapTools`. Fehlt am MCP-Verhalten etwas Allgemeines, gehört es
in `src/Toolbox.Host/Mcp`, damit es für alle Module gilt.

Im Modul deshalb **nie**: das Paket `ModelContextProtocol`, ein eigener MCP-Server oder Endpunkt, Prüfungen von Token,
Adresse oder Leserecht.

Für jede Funktion, auch wenn sie später zu einem bestehenden Modul dazukommt, entscheiden:

| Frage | Folge |
|---|---|
| Nützt sie einem Agenten? | Ja: Werkzeug und Test dazu. Nein: weglassen und am Ende mit Grund nennen. Ohne Werkzeug bleibt `MapTools` leer. |
| Ändert sie etwas, auch außerhalb der Toolbox? | `tools.Write`, sonst `tools.Read`. Agenten mit Leserecht sehen nur `Read`. |
| Geht dabei etwas verloren? | `destructive: true`, dann fragen viele Agenten erst nach. |
| Darf ein KI-Anbieter das Ergebnis sehen? | Was ein Werkzeug liefert, geht dorthin. Geheimnisse wie Passwörter nicht zurückgeben. |
| Kann das Ergebnis groß werden? | Listen kürzen oder seitenweise liefern, das Ganze über ein eigenes `_get`. |

- Name: `<id>_<tätigkeit>`, z. B. `links_list`. Alle Module teilen sich eine Werkzeugliste, deshalb wenige, klare
  Werkzeuge statt eines je Route.
- Die Beschreibung ist alles, was der Agent weiß: was es tut, Grenzen, und woher eine ID kommt.
- Regeln gehören in den Dienst (`LinkService`), dann gelten sie für Routen und Agenten gleich.

## Ablauf

**Bestehendes Modul erweitern:** Schritt 1 entfällt, das Skript legt nur neue an. Dienst, Route, Werkzeug, Seite und Test
ergänzen, bei neuen Feldern eine weitere Migration, dann prüfen (Schritt 5). In `module.json` steigt `version`:
Erst damit kommt es nach dem Merge in den Katalog und zu den Nutzern. Das gilt auch, wenn sich nur eine mitgebrachte
Bibliothek ändert, etwa wegen einer Lücke in EF Core oder SQLite.

Alle Befehle im Hauptordner des Repositorys.

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link
```

1. **Gerüst** anlegen wie oben; ohne `Link` entsteht ein Modul ohne Datenbank. Von den bestehenden Dateien ändert sich
   nur `Toolbox.slnx`.
2. **Fachliches** ausfüllen, zuerst `name` und `description` in `module.json`, auch unter `translations`. `Title` ist nur ein Beispielfeld: in `Link.cs`, `LinkService.cs`,
   `LinkTools.cs`, `LinksTests.cs` und unter `web` durch die echten Felder ersetzen. Für jede eigene Regel ein Test.
   Ablehnen mit `RejectedException`. Kommt eine Route dazu, gleich über ihr Werkzeug entscheiden.
3. **Migration**, erst wenn die Felder stehen. Vorher startet das Modul nicht.
   Ohne Datenbank entfällt sie.
   ```bash
   dotnet run .claude/skills/neues-modul/scripts/modul.cs -- migration Links Initial
   ```
   Ändern sich die Felder noch, bevor das Modul irgendwo lief: `Migrations/` löschen und neu erzeugen.
   Danach nur noch weitere Migrationen anhängen, jede mit höherer `dataVersion` und `version` in `module.json`.
4. **Seite** in `web/` fertig machen. Sie ist reines HTML und JavaScript, läuft abgeschottet und spricht nur über `sdk.js` mit
   ihrem Modul. Aussehen und Rückfragen kommen aus `kit/kit.js` und `kit/kit.css`. Im Browser ansehen, breit und schmal, und
   einmal nur mit der Tastatur bedienen.
5. **Prüfen:** erst das Modul, dann alles. Was die Ausgabe bedeutet, steht im Skill `testen`; die Fragen aus dem Skill
   `absichern` vorher durchgehen.
   ```bash
   bash .claude/skills/testen/scripts/testen.sh LinksTests TranslationTests
   bash .claude/skills/testen/scripts/testen.sh
   ```
   Tests für die Seite sind freiwillig, bei mehr als Anlegen und Löschen aber sinnvoll. Vorbild: `SnippetsPageTests` in
   `tests/Toolbox.Browser.Tests`.

## Muster

**Aufräumen** (einziger Weg für regelmäßige Arbeit: Das Modul schläft nach 10 Minuten ohne Anfrage ein, der Kern weckt es dafür):

```csharp
using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Links;

internal sealed class ReadLinksCleanup(LinksDbContext db, TimeProvider time) : ICleanupTask
{
    public Task RunAsync(CancellationToken ct)
    {
        var limit = time.GetUtcNow().UtcDateTime.AddDays(-30);
        return db.Links.Where(l => l.ReadAt <= limit).ExecuteDeleteAsync(ct);
    }
}
```

In `ConfigureServices`: `services.AddScoped<ICleanupTask, ReadLinksCleanup>();`, und in `module.json`: `"cleanupHours": 24`, sonst läuft es
nie. Abgelaufenes deshalb auch in `Own(...)` ausfiltern, dann ist es sofort unsichtbar. Dafür bekommt `Own` die
aktuelle Zeit aus dem `TimeProvider` des Dienstes.

**Aufräumen testen:**

- Aufräumen selbst: Uhr vorstellen, `_factory.RunCleanup("links")` aufrufen, Zeilen zählen.
- Unsichtbar schon vor dem Aufräumen: den Zeitpunkt in der Datenbank zurückdatieren statt die Uhr vorzustellen.

```csharp
// using Microsoft.Data.Sqlite;
private async Task<object?> Sql(string sql, params (string Name, object Value)[] parameters)
{
    await using var connection = new SqliteConnection(
        $"Data Source={Path.Combine(_factory.ModulesDirectory, "links", "data", "module.db")}");
    await connection.OpenAsync(Ct);
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    foreach (var (name, value) in parameters)
        command.Parameters.AddWithValue(name, value);
    return await command.ExecuteScalarAsync(Ct);
}

// Tabelle: <id>_<id>
Assert.Equal(1L, await Sql("SELECT COUNT(*) FROM links_links"));
await Sql("UPDATE links_links SET ReadAt = $at", ("$at", _factory.Clock.GetUtcNow().UtcDateTime.AddDays(-30)));
```

**Teilweise ändern** (`PATCH`): alle Felder im Record nullable; ein fehlendes Feld bleibt unverändert.

**Einstellungen** des Betreibers sind ganze Zahlen und stehen unter `settings` in `module.json`, siehe
[Einstellungen](../../../docs/modul-vertrag.md#einstellungen). Vorbild: `FileSettings.cs` in `src/Packages/Toolbox.Dateien`. Alles andere
sind Konstanten, und `config` enthält nichts weiter.

**Netz, Programme und andere Dienste ersetzbar machen:** Tests laufen ohne Internet, können aber keine Typen des
Moduls verwenden, weil sie es erst zur Laufzeit laden. Deshalb unter der Modul-ID eine Funktion eintragen,
in deren Signatur nur Typen aus .NET stehen:

```csharp
// Modul, in ConfigureServices
services.AddKeyedSingleton<Func<string, CancellationToken, Task<IPAddress[]>>>(
    Id, (_, _) => System.Net.Dns.GetHostAddressesAsync);

// Modul, im Handler
[FromKeyedServices("dns")] Func<string, CancellationToken, Task<IPAddress[]>> resolve

// Test, vor dem ersten Client
_factory.ReplaceModuleServices = services => services.AddKeyedSingleton<Func<string, CancellationToken, Task<IPAddress[]>>>(
    "dns", (_, _) => (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1") }));
```

Ein Zeitlimit für solche Aufrufe mit `WaitAsync(limit, time, ct)` und dem `TimeProvider` setzen, dann gilt im Test
die Testuhr.

**Schwere Aufgaben:** Ein Absturz trifft nur das eigene Modul, der Speicher gehört aber allen. Mehr als 256 MB für den Heap
von .NET bekommt ein Modul nicht. Was mehr als etwa 100 MB braucht oder länger als ein paar Sekunden rechnet, kommt unter `heavy` in
`module.json` und läuft mit `IHeavyWork` im eigenen Prozess, siehe [Schwere Aufgaben](../../../docs/modul-vertrag.md#schwere-aufgaben).
Vorbild: `Program.cs` und `Worker.cs` in `src/Packages/Toolbox.Dokumente`.

## Stolperstellen

| Symptom | Ursache |
|---|---|
| Route antwortet 404 | ID in Klasse, `module.json` und Projektname (ohne `Toolbox.`, klein) nicht gleich, oder das Modul ist abgeschaltet. |
| Route antwortet 503 | Das Modul startet nicht. Der Grund steht im Log, im Test in `_factory.LogMessages`. „No migrations were found“ oder „pending changes“: Es fehlt eine Migration. |
| Route antwortet 500, im Log „no such column“ | Neue Migration, aber `dataVersion` ist nicht gestiegen. |
| Test bekommt unter `/ping` ein `pong` | Die ID in `ToolboxFactory` passt zu keinem Projekt unter `src/Packages`, es läuft das Testmodul. |
| Verbindung nach außen scheitert nur im Image | `"rights": ["network"]` fehlt. Unter macOS und Windows gibt es keine Abschottung, dort fällt es nicht auf. |
| Seite bleibt leer, in der Konsole steht „Content Security Policy“ | Skript in der Seite, `onclick="…"`, `fetch` oder etwas von einer fremden Adresse. |
| Text bleibt englisch, `TranslationTests` scheitert | Der Eintrag in `de.json` oder `web/texte.js` fehlt oder ist anders geschrieben als im Code. |
| 403 mit Token | Token nennt das Modul nicht. |
| Modul startet nicht: „tool name … is invalid“ | Ein Name beginnt nicht mit `<id>_`. |
| `CreateTokenClient("anna")` scheitert mit 400 | Ein Token braucht ein aktives Modul; für „falsches Modul“ gibt es `good`. |
| `Dns.…` oder ein anderer .NET-Typ wird nicht gefunden | Das Modul heißt genauso, gemeint ist sein Namensraum. Voll ausschreiben: `System.Net.Dns`. |
| Sortieren nach Zeit schlägt fehl | `DateTime` in UTC aus `TimeProvider`, nie `DateTimeOffset`. |
| Nach `dotnet ef` von Hand liegen fremde DLLs im Modul | `dotnet restore src/Packages/Toolbox.Links`; das Skript macht das selbst. |

## Gehört nicht automatisch dazu

`Toolbox.Client` und Desktop-App kennen nur Snippets; nur auf Wunsch erweitern. Zum Schluss sagen:

- Welche Werkzeuge KI-Agenten bekommen und welche Funktionen bewusst keines haben.
- Die Adresse für Agenten bleibt dieselbe (`docs/mcp.md`). **Neues Modul:** Der Agent braucht ein neues Token, das
  `links` nennt. **Neues Werkzeug in einem bestehenden Modul:** Vorhandene Tokens bekommen es nach dem Update sofort,
  ein schreibendes, wenn sie schreiben dürfen.
- Nach dem Update installiert die Toolbox das Modul selbst und gibt es für alle frei. Einschränken kann es ein Admin auf der
  Seite „Module“. Mit `rights` oder `downloads` muss er es dort erst installieren.
- Welche Grenzen und Regeln du selbst festgelegt hast.
