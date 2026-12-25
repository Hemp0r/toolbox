---
name: neues-modul
description: Verwenden, wenn in der Toolbox (Toolbox.slnx, src/Modules) ein neues Modul, ein neuer Dienst oder ein neues Werkzeug unter /api/<id> entstehen soll, wenn ein Modul neue Routen, Funktionen oder MCP-Werkzeuge für KI-Agenten bekommt, z. B. Dateiablage, Secrets, Konverter, Ping oder DNS, oder wenn ein Modul eine EF-Migration braucht, nicht geladen wird oder in Tests mit 404 antwortet.
---

# Neues Modul

Ein Skript legt Projekt und Tests an und trägt das Modul in `Toolbox.slnx` ein; Tests und Image finden es von selbst. Danach bleibt nur das Fachliche. `Toolbox.Snippets`,
den Kern und das Skript musst du dafür nicht lesen: das Gerüst folgt schon ihrem Muster.
Den vollständigen Vertrag beschreibt `docs/modul-schreiben.md`; lies dort nur den Abschnitt, den du brauchst.

## Vorher klären

Was aus der Anfrage nicht hervorgeht, selbst sinnvoll festlegen und am Ende nennen. Nur fragen, wenn die
Antwort das Modul grundlegend ändert.

- **Name:** Die ID ist der Modulname in Kleinbuchstaben (`Links` → `links`).
- **Speichert es etwas?** Dann hat es einen Eintrag (Einzahl, `Link`), sonst keine Datenbank.
- **Läuft etwas ab?** Dann Aufräumaufgabe, siehe unten.
- **Was sollen KI-Agenten damit tun?** Gehört bei jedem Modul und jeder neuen Funktion dazu, siehe unten.
- **Gehört es zur Toolbox?** Alles unter `src/Modules` kommt ins Image. Ein eigenes Modul, das dort nicht hin soll,
  liegt außerhalb davon und kommt über den eingebundenen Ordner `/modules` dazu.

## MCP immer mitdenken

Der **Kern** ist der MCP-Server: eine Adresse (`/mcp`), dazu Port, erlaubte Adressen, Tokens, Rechte, Fehlertexte und
Protokoll. Ein Modul **hängt nur Werkzeuge ein**, in `MapTools`. Fehlt am MCP-Verhalten etwas Allgemeines, gehört es
in `src/Toolbox.Host/Mcp`, damit es für alle Module gilt.

Im Modul deshalb **nie**: das Paket `ModelContextProtocol`, ein eigener MCP-Server oder Endpunkt, Prüfungen von Token,
Adresse oder Leserecht.

Für jede Funktion, auch wenn sie später zu einem bestehenden Modul dazukommt, entscheiden:

| Frage | Folge |
|---|---|
| Nützt sie einem Agenten? | Ja: Werkzeug und Test dazu. Nein: weglassen und am Ende mit Grund nennen. Mindestens ein Werkzeug braucht jedes Modul. |
| Ändert sie etwas, auch außerhalb der Toolbox? | `tools.Write`, sonst `tools.Read`. Agenten mit Leserecht sehen nur `Read`. |
| Geht dabei etwas verloren? | `destructive: true`, dann fragen viele Agenten erst nach. |
| Darf ein KI-Anbieter das Ergebnis sehen? | Was ein Werkzeug liefert, geht dorthin. Geheimnisse wie Passwörter nicht zurückgeben. |
| Kann das Ergebnis groß werden? | Listen kürzen oder seitenweise liefern, das Ganze über ein eigenes `_get`. |

- Name: `<id>_<tätigkeit>`, z. B. `links_list`. Alle Module teilen sich eine Werkzeugliste, deshalb wenige, klare
  Werkzeuge statt eines je Route.
- Die Beschreibung ist alles, was der Agent weiß: was es tut, Grenzen, und woher eine ID kommt.
- Regeln gehören in den Dienst (`LinkService`), dann gelten sie für Routen und Agenten gleich.

## Ablauf

**Bestehendes Modul erweitern:** Schritt 1 entfällt, das Skript legt nur neue an. Dienst, Route, Werkzeug und Test
ergänzen, bei neuen Feldern eine weitere Migration, dann prüfen (Schritt 4).

Alle Befehle im Hauptordner des Repositorys.

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link
```

1. **Gerüst** anlegen wie oben; ohne `Link` entsteht ein Modul ohne Datenbank. Von den bestehenden Dateien ändert sich
   nur `Toolbox.slnx`. Testprojekt und Dockerfile nehmen jedes Projekt unter `src/Modules`.
2. **Fachliches** ausfüllen. `Title` ist nur ein Beispielfeld: in `Link.cs`, `LinkService.cs`,
   `LinkTools.cs` und `LinksTests.cs` durch die echten Felder ersetzen. Für jede eigene Regel ein Test.
   Ablehnen mit `RejectedException`. Kommt eine Route dazu, gleich über ihr Werkzeug entscheiden.
3. **Migration**, erst wenn die Felder stehen. Vorher lädt der Kern das Modul nicht.
   Ohne Datenbank entfällt sie.
   ```bash
   dotnet run .claude/skills/neues-modul/scripts/modul.cs -- migration Links Initial
   ```
   Ändern sich die Felder noch, bevor das Modul irgendwo lief: `Migrations/` löschen und neu erzeugen.
   Danach nur noch weitere Migrationen anhängen.
4. **Prüfen:** erst das Modul, dann alles.
   ```bash
   dotnet build && dotnet test --no-build --project tests/Toolbox.Tests --filter-class "*LinksTests"
   dotnet test --no-build --solution Toolbox.slnx
   dotnet publish src/Modules/Toolbox.Links -c Release -o "$(mktemp -d)/links"
   ```
   Die Testausgabe enthält viele Logzeilen; `| grep -v '^{'` blendet sie aus.
   Im Ausgabeordner liegen nur `Toolbox.Links.*` und eigene Pakete, kein EF Core, SQLite oder `Toolbox.Abstractions`.

## Muster

**Aufräumen** (einziger Weg für Hintergrundarbeit; ein `IHostedService` führt zur Ablehnung des Moduls):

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

In `ConfigureServices`: `services.AddScoped<ICleanupTask, ReadLinksCleanup>();`. Der Kern räumt nur stündlich auf.
Abgelaufenes deshalb auch in `Own(...)` ausfiltern, dann ist es sofort unsichtbar. Dafür bekommt `Own` die
aktuelle Zeit aus dem `TimeProvider` des Dienstes.

**Aufräumen testen:** `_factory.Clock.Advance` ab einer Stunde startet das Aufräumen auch im Hintergrund.

- Aufräumen selbst: Uhr vorstellen, `RunCleanup()` aufrufen, Zeilen zählen.
- Unsichtbar schon vor dem Aufräumen: den Zeitpunkt in der Datenbank zurückdatieren statt die Uhr vorzustellen.

```csharp
// using Microsoft.Data.Sqlite; using Microsoft.Extensions.DependencyInjection;
// using Microsoft.Extensions.Hosting; using Toolbox.Host.Maintenance;
private Task RunCleanup()
    => _factory.Services.GetServices<IHostedService>().OfType<CleanupService>().Single().RunOnceAsync(Ct);

private async Task<object?> Sql(string sql, params (string Name, object Value)[] parameters)
{
    await using var connection = new SqliteConnection(
        $"Data Source={Path.Combine(_factory.DataDirectory, "toolbox.db")}");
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

**Einstellungen:** in `ConfigureServices` lesen und prüfen. Bei einem ungültigen Wert eine Ausnahme mit klarer
Meldung werfen: nur dieses Modul fällt aus, der Grund steht unter `/api/modules`. Im Container heißt
`Dns:TimeoutSeconds` dann `Dns__TimeoutSeconds`, im Test `_factory.Settings["Dns:TimeoutSeconds"] = "2"`.

**Netz, Programme und andere Dienste ersetzbar machen:** Tests laufen ohne Internet, können aber keine Typen des
Moduls verwenden, weil es erst zur Laufzeit geladen wird. Deshalb unter der Modul-ID eine Funktion eintragen,
in deren Signatur nur Typen aus .NET stehen:

```csharp
// Modul, in ConfigureServices
services.AddKeyedSingleton<Func<string, CancellationToken, Task<IPAddress[]>>>(
    Id, (_, _) => System.Net.Dns.GetHostAddressesAsync);

// Modul, im Handler
[FromKeyedServices("dns")] Func<string, CancellationToken, Task<IPAddress[]>> resolve

// Test, vor dem ersten Client
_factory.ReplaceServices = services => services.AddKeyedSingleton<Func<string, CancellationToken, Task<IPAddress[]>>>(
    "dns", (_, _) => (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1") }));
```

Ein Zeitlimit für solche Aufrufe mit `WaitAsync(limit, time, ct)` und dem `TimeProvider` setzen, dann gilt im Test
die Testuhr.

**Schwere Aufgaben:** Braucht eine Funktion mehr als etwa 100 MB, rechnet länger als ein paar Sekunden oder gibt fremde
Dateien an eine Bibliothek in C (Bilder, PDF, Video), läuft sie über `IHeavyWork` in einem eigenen Prozess. Nie im
Prozess der Toolbox und nie mit eigener Sperre: Über alle Module darf nur eine zugleich laufen. Aufbau, Projektdatei und
Regeln stehen in `docs/modul-schreiben.md` unter „Eigene Pakete“, das Beispiel ist `Toolbox.Bilder`. Jede Testklasse,
die eine schwere Aufgabe startet, trägt `[Collection("Schwere Aufgaben")]`: `BilderTests` prüft, dass nirgends ein Ordner
`toolbox-aufgabe-*` übrig bleibt, und fiele sonst durch.

## Stolperstellen

| Symptom | Ursache |
|---|---|
| Route antwortet 404 | Modul nicht aktiv. Grund steht im Log und unter `/api/modules` (Browser-Sitzung, im Test `CreateSessionClient`). Bei „konnte nicht migriert werden“ fehlt die Migration oder passt nicht mehr zu den Feldern. |
| Test bekommt `pong` oder 404 trotz aktivem Modul | Die ID in `ToolboxFactory` passt zu keinem Projekt `src/Modules/Toolbox.<Modul>`, es läuft das Testmodul. |
| 403 mit Token | Token nennt das Modul nicht. |
| Modul inaktiv: „meldet keine MCP-Werkzeuge an“ oder „Werkzeugname … ungültig“ | `MapTools` fehlt oder ein Name beginnt nicht mit `<id>_`. |
| `CreateTokenClient("anna")` scheitert mit 400 | Ein Token braucht ein aktives Modul; für „falsches Modul“ gibt es `good`. |
| `Dns.…` oder ein anderer .NET-Typ wird nicht gefunden | Das Modul heißt genauso, gemeint ist sein Namensraum. Voll ausschreiben: `System.Net.Dns`. |
| Antwort bricht mittendrin ab, im Log „endete mittendrin mit Code“ | Das Programm einer schweren Aufgabe scheiterte, nachdem schon Ergebnis geschrieben war. Vorher prüfen und ablehnen. |
| Immer der Text aus `Failed` | Das Programm stürzt ab (Meldung im Log des Containers) oder schreibt mit `Console.Write` in das Ergebnis. |
| Endpunktname schon vergeben | `WithName` gilt über alle Module: `links-liste`. |
| Sortieren nach Zeit schlägt fehl | `DateTime` in UTC aus `TimeProvider`, nie `DateTimeOffset`. |
| Nach `dotnet ef` von Hand liegen fremde DLLs im Modul | `dotnet restore src/Modules/Toolbox.Links`; das Skript macht das selbst. |

## Gehört nicht automatisch dazu

Webseite, `Toolbox.Client` und Desktop-App kennen nur Snippets; nur auf Wunsch erweitern. Zum Schluss sagen:

- Welche Werkzeuge KI-Agenten bekommen und welche Funktionen bewusst keines haben.
- Die Adresse für Agenten bleibt dieselbe (`docs/mcp.md`). **Neues Modul:** Der Agent braucht ein neues Token, das
  `links` nennt. **Neues Werkzeug in einem bestehenden Modul:** Vorhandene Tokens bekommen es nach dem Update sofort,
  ein schreibendes, wenn sie schreiben dürfen.
- Ist `Modules__Enabled` gesetzt, muss die neue ID dort dazu.
- Welche Grenzen und Regeln du selbst festgelegt hast.
