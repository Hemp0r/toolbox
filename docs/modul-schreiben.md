# Ein Modul schreiben

Ein Modul ist ein eigenes Programm mit einer Webseite, verpackt in eine ZIP-Datei. Die Toolbox startet es, wenn jemand es
braucht, schottet es ab und reicht ihm alles unter `/api/<id>` weiter, erst nach der Anmeldung. Diese Seite zeigt den Weg mit
C# und dem SDK aus `src/Toolbox.Module`. Was dahinter passiert, steht im [Vertrag für Module](modul-vertrag.md). Das Beispiel
heißt `hallo`.

**Schneller mit Skript:** Es legt Projekt, Webseite und Tests an und trägt das Modul in `Toolbox.slnx` ein. Mit Claude Code
übernimmt das der Skill `/neues-modul`.

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link
```

Von Hand gehört außer den Schritten unten nur das Projekt in `Toolbox.slnx` dazu (`dotnet sln add` braucht dafür
`--include-references false`). Tests und Image nehmen jedes Projekt unter `src/Packages`.

## Regeln

- Die ID besteht aus `a-z` und `0-9`, beginnt mit einem Buchstaben und hat höchstens 32 Zeichen. Sie steht in `module.json`
  und in der Modulklasse und ist der Projektname ohne `Toolbox.` in Kleinbuchstaben.
- Reserviert sind `me`, `modules`, `tokens`, `connect`, `share` und `core`.
- Je Modul genau eine **öffentliche** Klasse mit `IModule` und **parameterlosem Konstruktor**.
- `MapTools` gehört immer dazu, ohne [Werkzeuge](#mcp-werkzeuge) bleibt es leer.
- **Das Modul kann jederzeit enden**, spätestens nach 10 Minuten ohne Anfrage. Was bleiben soll, gehört sofort in die
  Datenbank. Ein `IHostedService` läuft nur, solange das Modul wach ist; für regelmäßige Arbeit gibt es
  [`ICleanupTask`](#regelmäßig-aufräumen).
- **Verbindungen nach außen** gehen nur mit `"rights": ["network"]` in `module.json`.
- **Einstellungen des Betreibers** sind ganze Zahlen und stehen mit Grenzen und Vorgabe unter
  [`settings`](modul-vertrag.md#einstellungen) in `module.json`. In `ConfigureServices` liest du sie mit
  `config.GetValue<long>("days")`, der Wert ist immer da und schon geprüft. Sonst ist `config` leer. Alle anderen Grenzen sind
  Konstanten, und was Nutzer einstellen, speichert das Modul.
- Wer im Modul was darf, regeln [Rollen](modul-vertrag.md#rollen).
- Module rufen sich nicht gegenseitig auf.

## 1. Projekt anlegen

`src/Packages/Toolbox.Hallo/Toolbox.Hallo.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk" />
```

Das SDK, der Baukasten für die Webseite und das Packen kommen aus `src/Packages/Directory.Build.props` und `.targets`.

`src/Packages/Toolbox.Hallo/module.json`, alle Felder erklärt der [Vertrag](modul-vertrag.md#modulejson):

```json
{
  "contract": "1.0",
  "id": "hallo",
  "name": "Hello",
  "description": "Greets you.",
  "version": "1.0.0",
  "run": "Toolbox.Hallo.dll",
  "page": "web/index.html",
  "translations": {
    "de": { "name": "Hallo", "description": "Begrüßt dich." }
  }
}
```

`src/Packages/Toolbox.Hallo/de.json`, siehe [Sprachen](#sprachen):

```json
{
  "Hello {0}": "Hallo {0}"
}
```

`src/Packages/Toolbox.Hallo/Program.cs`:

```csharp
using Toolbox.Hallo;
using Toolbox.Module;

return await ModuleProgram.RunAsync(new HalloModule());
```

## 2. Modul schreiben

`src/Packages/Toolbox.Hallo/HalloModule.cs`:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Hallo;

public sealed class HalloModule : IModule
{
    public string Id => "hallo";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
    }

    public void MapEndpoints(RouteGroupBuilder group)
        => group.MapGet("/", (ICurrentUser user) => T($"Hello {user.Name}").ToString());

    public void MapTools(ModuleTools tools)
        => tools.Read("hallo_greeting", "Greets the user.", (ICurrentUser user) => T($"Hello {user.Name}"));
}
```

`ICurrentUser` liefert ID, Name und Rollen des angemeldeten Nutzers. Ein API-Token muss das Modul nennen
(`"modules": ["hallo"]`), sonst antwortet der Kern mit 403.

Wer das Modul benutzen darf und ob es an ist, legt ein Admin auf der Seite „Module“ fest. Das Modul merkt davon nichts: Es
bekommt nur Anfragen, die der Kern schon erlaubt hat. Seine Routen erscheinen von selbst unter `/docs`.

## 3. Webseite

Drei Dateien reichen, ein Build für JavaScript ist nicht nötig. `src/Packages/Toolbox.Hallo/web/index.html`:

```html
<!doctype html>
<html lang="en">
<head>
    <meta charset="utf-8">
    <meta name="viewport" content="width=device-width, initial-scale=1">
    <title>Hello</title>
    <link rel="stylesheet" href="kit/kit.css">
    <script type="module" src="seite.js"></script>
</head>
<body>
    <div id="gruss"></div>
</body>
</html>
```

`src/Packages/Toolbox.Hallo/web/seite.js`:

```js
import { api, language } from './_toolbox/v1/sdk.js';
import { el, message } from './kit/kit.js';

document.documentElement.lang = language;
const greeting = document.getElementById('gruss');

try {
    greeting.replaceChildren(el('h1', null, await (await api.get('')).text()));
} catch (error) {
    greeting.replaceChildren(message(error.detail, { error: true }));
}
```

Die Seite läuft abgeschottet: kein `fetch`, keine Skripte und Schriften von anderen Adressen. Was stattdessen geht, steht
unter [Webseite](modul-vertrag.md#webseite) im Vertrag, mit allen Funktionen des SDK und dem Baukasten. Der Ordner `web`
ist für jeden lesbar, der das Modul benutzen darf. Eine größere Seite als Vorbild: `src/Packages/Toolbox.Snippets/web`.

## Sprachen

Im Code steht Englisch, Deutsch in Dateien daneben. Welche Sprache gilt, entscheidet die
[Anfrage](modul-vertrag.md#sprachen).

- **C#:** `T($"…")` ergibt einen `Text`, der seine Sprache erst bei der Ausgabe bekommt. Er passt in eine `RejectedException`, in
  JSON und als Ergebnis eines Werkzeugs; `ToString()` macht daraus einen `string`. Das `$` muss immer stehen. Mit `de.json`
  im Projekt ist `T` überall da, ohne `using`.
- **`de.json`:** links der englische Text mit `{0}`, `{1}` für die Werte, rechts der deutsche. Fehlt ein Eintrag oder ist einer
  übrig, scheitert `TranslationTests`, ebenso bei deutschem Text im Code.
- **Webseite:** mit `language` aus dem SDK, die Übersetzungen in `texte.js` neben der Seite. Vorbild ist
  `src/Packages/Toolbox.Snippets/web/texte.js`.
- **`module.json`:** Übersetzungen unter `translations`.
- **Nur Englisch:** Beschreibungen für KI-Agenten und Texte fürs Log.

## 4. Ausliefern

**Mit dem Image:** Wer es selbst baut, muss nichts weiter tun. Die Toolbox installiert jedes Modul aus `src/Packages` beim
Start selbst und gibt es für alle frei. Nur wenn in `module.json` `rights` oder `downloads` stehen, wartet sie auf einen Admin,
der es auf der Seite „Module“ installiert. Ein neueres Image bringt das Modul auf den neuen Stand.

**Über den Katalog:** Sobald auf `main` in `module.json` eine höhere `version` steht, veröffentlicht das CI das Modul aus
`src/Packages`, und jede Toolbox bietet es ihren Admins an, auch ohne neues Image. Ohne höhere `version` bekommen sie nichts
Neues. **Das gilt auch für Lücken in Bibliotheken:** Steckt der Fehler in EF Core oder SQLite, braucht jedes Modul, das sie
mitbringt, eine höhere `version`. Eine veröffentlichte Version ändert sich nie mehr, eine kleinere lehnt das CI ab.

**Über ein eigenes Repository:** Andere können es als [Quelle eintragen](authelia.md#module-aus-fremden-repositories), wenn darin eine
`toolbox.json` liegt. Wie sie aussieht, steht im [Vertrag](modul-vertrag.md#toolboxjson). Bis es dafür eine Vorlage gibt, schreibst
du sie von Hand und lädst die Pakete selbst hoch, etwa als Release.

**Als Paket:** Der Befehl legt `pakete/hallo-1.0.0.zip` an. Ein Admin lädt es auf der Seite „Module“ hoch, wenn der Betreiber
das [erlaubt hat](authelia.md#module-installieren).

```bash
dotnet publish src/Packages/Toolbox.Hallo -c Release -p:ModulePackageDir="$PWD/pakete"
```

Soll ein Modul nur als Paket entstehen und nicht ins Image, gehört es in einen anderen Ordner der Toolbox, etwa
`eigene/Toolbox.Hallo`. Dorthin kommen zwei Dateien mit den Einstellungen für den Build. `eigene/Directory.Build.props`:

```xml
<Project>
  <Import Project="../src/Packages/Directory.Build.props" />
</Project>
```

`eigene/Directory.Build.targets`:

```xml
<Project>
  <Import Project="../src/Packages/Directory.Build.targets" />
</Project>
```

## MCP-Werkzeuge

Den MCP-Server stellt der Kern, mit einer Adresse für alle Module ([Einrichtung](mcp.md)). Er kümmert sich um Port,
erlaubte Adressen, Tokens, Rechte und Fehlertexte. Ein Modul hängt in `MapTools` nur seine Werkzeuge ein und bringt
selbst kein MCP-Paket mit:

```csharp
tools.Read("hallo_list", "Lists the user's greetings.",
    (GrussService gruesse, CancellationToken ct) => gruesse.ListAsync(ct));
tools.Write("hallo_delete", "Deletes a greeting permanently.",
    ([Description("ID from hallo_list")] Guid id, GrussService gruesse, CancellationToken ct) => gruesse.DeleteAsync(id, ct),
    destructive: true);
```

- Namen: `a-z`, `0-9` und `_`, höchstens 64 Zeichen, beginnend mit `<id>_`.
- `Read` ändert nichts. Alles andere ist `Write`; Agenten mit Leserecht sehen es nicht.
- Dienste und `CancellationToken` kommen vom Modul, alle übrigen Parameter vom Agenten. Was ein Parameter
  bedeutet, sagt `[Description]`.
- Mit einer `RejectedException` ablehnen: Der Agent bekommt den Text, eine Route Problem Details mit dem
  passenden Status. Bei jeder anderen Ausnahme erfährt er nur, dass etwas schiefging.
- Regeln in einen Dienst legen, den Routen und Werkzeuge benutzen, wie `SnippetService`.

## Datenbank

Jedes Modul hat seine eigene SQLite-Datei. Der Kern sichert sie täglich und vor jedem Update, das sie ändert. Für den Aufbau
sorgen Migrationen von EF Core.

`src/Packages/Toolbox.Hallo/HalloDbContext.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Toolbox.Abstractions;

namespace Toolbox.Hallo;

public sealed class Gruss
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string Text { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class HalloDbContext(DbContextOptions<HalloDbContext> options)
    : ModuleDbContext(options, "hallo")
{
    public DbSet<Gruss> Gruesse => Set<Gruss>();

    protected override void BuildModel(ModelBuilder model)
        => model.Entity<Gruss>().ToTable("gruesse");
}

/// <summary>Nur für "dotnet ef".</summary>
internal sealed class HalloDbContextFactory : IDesignTimeDbContextFactory<HalloDbContext>
{
    public HalloDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<HalloDbContext>()
            .UseSqlite("Data Source=design-time.db",
                sqlite => sqlite.MigrationsHistoryTable("hallo___EFMigrationsHistory"))
            .Options);
}
```

In `ConfigureServices` eintragen:

```csharp
services.AddModuleDbContext<HalloDbContext>(Id);
```

In `module.json` kommt der Stand der Daten dazu, `"dataVersion": 1`. Dann die Migration erzeugen:

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- migration Hallo Initial
```

**Jede weitere Migration braucht eine höhere `dataVersion` und `version`,** sobald das Modul irgendwo lief. Sonst führt der Kern
sie dort nicht aus. Wie das Modul beim Update mit älteren Daten umgehen muss, steht unter
[Start und Ende](modul-vertrag.md#start-und-ende).

Dabei beachten:

- Nutzer-ID aus `ICurrentUser` speichern und jede Abfrage nach ihr filtern.
- IDs mit `Guid.CreateVersion7()`, Zeiten als `DateTime` in UTC aus `TimeProvider`,
  kein `DateTimeOffset` (SQLite kann danach nicht sortieren).
- Fehler als Problem Details. Keine Inhalte und Tokens loggen.

## Regelmäßig aufräumen

Klassen mit `ICleanupTask` führt das Modul aus, wenn der Kern es dazu auffordert: beim Start der Toolbox und dann alle
`cleanupHours` Stunden. Ohne `"cleanupHours": 24` in `module.json` geschieht das nie. Alle zusammen haben
**10 Minuten**, danach wird `ct` abgebrochen. Ist das Modul abgeschaltet, räumt es nicht auf.

`src/Packages/Toolbox.Hallo/HalloCleanup.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Toolbox.Abstractions;

namespace Toolbox.Hallo;

internal sealed class HalloCleanup(HalloDbContext db, TimeProvider time) : ICleanupTask
{
    public Task RunAsync(CancellationToken ct)
    {
        var limit = time.GetUtcNow().UtcDateTime.AddDays(-30);
        return db.Gruesse.Where(g => g.CreatedAt < limit).ExecuteDeleteAsync(ct);
    }
}
```

In `ConfigureServices` eintragen:

```csharp
services.AddScoped<ICleanupTask, HalloCleanup>();
```

## Eigene Pakete und schwere Aufgaben

Eigene NuGet-Pakete kommen in die Projektdatei, ihre Version in `Directory.Packages.props`. ASP.NET Core, EF Core und SQLite
bringt das SDK schon mit.

Ein Absturz trifft nur das eigene Modul. Der Speicher gehört aber allen: Der Container hat 768 MB, davon bekommt ein Modul
höchstens 256 MB für den Heap von .NET. Wer viel davon braucht, rechnet am besten nur eine Sache auf einmal, mit einem
`SemaphoreSlim`. Nach 90 Sekunden ohne Antwort gibt der Kern eine Anfrage auf.

## Testen

`tests/Toolbox.Tests` startet mit `new ToolboxFactory(["hallo"])` den ganzen Kern samt Modul, im selben Prozess und mit
gestellter Uhr. Das Skript legt passende Tests an, `SnippetTests` ist das große Vorbild, für Seiten
`SnippetsPageTests` in `tests/Toolbox.Browser.Tests`.

## Module im Kern

Bilder, Dateien und Dokumente liegen noch unter `src/Modules` und laufen im Prozess des Kerns. Sie ziehen nach und nach um,
neue entstehen dort nicht mehr. **Einzige Ausnahme:** Ein Modul braucht [öffentliche Routen](#öffentliche-routen), denn die
kennt der Vertrag noch nicht. Vorbild für Projektdatei und Aufbau ist `src/Modules/Toolbox.Dateien`.

**Diese Module haben die vollen Rechte der Toolbox** und können alle Daten lesen. Die Modulklasse sieht gleich aus, sonst gilt:

- Die ID ist gleich dem **Ordnernamen** neben dem Kern. Fertige Module lassen sich auch unter `/modules` einbinden, je eins in
  einem Unterordner mit genau einer `*.deps.json`. Liegt dieselbe ID in zwei Ordnern, startet die Toolbox nicht.
- Alle teilen sich die Datenbank des Kerns. Tabellen bekommen das Präfix `<id>_`, Migrationen laufen bei jedem Start, eine
  `dataVersion` gibt es nicht.
- Kein `IHostedService` und kein `AllowAnonymous`, sonst wird das Modul abgelehnt. Aufgeräumt wird stündlich.
- Endpunktnamen (`WithName`) müssen über alle Module eindeutig sein: `hallo-gruss`.
- Pakete dürfen keine neueren Versionen von ASP.NET Core, `Microsoft.Extensions.*`, `Microsoft.OpenApi`, EF Core und SQLite
  verlangen als der Kern.
- `Modules__Enabled` wählt aus, welche geladen werden, und Einstellungen kommen über `config`.
- Ein fehlerhaftes Modul wird übersprungen. `/api/modules` nennt den Grund, aber nur mit Browser-Sitzung.

### Öffentliche Routen

Nur für Einträge, die der Nutzer ausdrücklich ohne Anmeldung erreichbar macht. Dafür implementiert das Modul zusätzlich
`IPublicModule`. Diese Routen gibt es nur am öffentlichen Port, unter einer eigenen Adresse, und nur, wenn der Betreiber
sie mit `Share__Url` [eingerichtet](authelia.md#öffentliche-links) hat. Am normalen Port gibt es sie nicht.

```csharp
public sealed class HalloModule : IModule, IPublicModule
{
    // … wie oben, dazu (Gruss hat hier noch ein Feld "Public"):

    public void MapPublicEndpoints(RouteGroupBuilder group)
        => group.MapGet("/hallo/{id:guid}", async (Guid id, HalloDbContext db, IPublicAccess access, CancellationToken ct) =>
        {
            var gruss = await db.Gruesse.SingleOrDefaultAsync(g => g.Id == id && g.Public, ct);
            // Ist der Besitzer gesperrt, gibt es seine Einträge hier nicht.
            return gruss is not null && await access.IsActiveAsync(gruss.UserId, ct)
                ? Results.Text(gruss.Text)
                : Results.NotFound();
        });
}
```

Öffentlich machen darf nur eine Browser-Sitzung, kein API-Token und kein KI-Agent. Das prüft `RequireAllowed`, im
Dienst und **bevor** etwas gespeichert wird:

```csharp
if (request.Public)
    access.RequireAllowed();
```

- **Voreingestellt ist nicht öffentlich.**
- Die Adresse beginnt bei `/`, ohne die Modul-ID. Meldet ein anderes Modul denselben Weg schon an, wird dieses nicht
  eingehängt. Die Namen von Parametern, ihre Regeln und die Methode zählen dabei nicht: `/{id}` und `/{name}` sind
  derselbe Weg.
- Weder `AllowAnonymous` noch `RequireAuthorization` verwenden, und nicht selbst nach Port, Sitzung oder Token sehen.
  `ICurrentUser` gibt es hier nicht, Cookie und Token entfernt der Kern vorher.
- Gesperrt, abgelaufen, nicht öffentlich und unbekannt gleich beantworten, mit `Results.NotFound()` oder
  `RejectedException.NotFound()`. Der Kern macht aus jedem 404 dieselbe Seite. Wer die Antwort stattdessen selbst in
  `HttpResponse` schreibt, umgeht das.
- Der Kern begrenzt auf 60 Anfragen je Absender und Minute und auf 4 KB Inhalt. `no-store`, `noindex` und die Content
  Security Policy setzt er bei jeder Antwort; eigene Angaben dazu ersetzt er.

### Schwere Aufgaben

`IHeavyWork` nimmt sie entgegen, damit kein Absturz die ganze Toolbox mitreißt. Schwer ist eine, wenn sie mehr als etwa 100 MB braucht, länger als
ein paar Sekunden rechnet oder fremde Dateien an eine Bibliothek in C gibt. Über alle Module läuft nur eine zugleich,
denn der Container hat 768 MB. Das Modul ist dabei auch das Programm, das die Arbeit macht. In der Projektdatei:

```xml
<OutputType>Exe</OutputType>
<UseAppHost>false</UseAppHost>
<ServerGarbageCollection>false</ServerGarbageCollection>
<ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>
<InvariantGlobalization>true</InvariantGlobalization>
```

```xml
<ProjectReference Include="..\..\Toolbox.Worker\Toolbox.Worker.csproj" />
```

Die Route gibt die Anfrage an `IHeavyWork` weiter. Der Body wird zur Eingabe, das Ergebnis zur Antwort:

```csharp
group.MapPost("/verkleinern", (HttpContext http, IHeavyWork heavy, CancellationToken ct) =>
    heavy.RunAsync(http, new HeavyJob
    {
        Program = typeof(Verkleinern),
        Arguments = ["1600"],
        MediaType = "image/jpeg",
        MaxInputBytes = 30_000_000,
        TooLarge = T($"The file is too large. The limit is 30 MB.").ToString(),
        TooSlow = T($"Resizing takes too long.").ToString(),
        Failed = T($"The picture could not be resized.").ToString(),
    }, ct));
```

Das Programm läuft im eigenen Prozess, ohne `Toolbox.Abstractions`, Dienste und Einstellungen:

```csharp
internal static class Verkleinern
{
    public static int Main(string[] args) => WorkerProgram.Run(args, (own, data, result) =>
    {
        if (data.Count == 0)
            throw new WorkerException(T($"The file is empty."));
        // own ist ["1600"], data die ganze Eingabe, result nimmt das Ergebnis an.
    });
}
```

- Ablehnen mit `WorkerException`, bevor etwas in `result` steht. Danach bricht die Toolbox die Antwort nur noch ab,
  damit kein halbes Ergebnis als fertig ankommt.
- Nichts mit `Console.Write` ausgeben, die Standardausgabe gehört dem Ergebnis. Fehler gehen nach `Console.Error`.
- Zwischendateien nach `Path.GetTempPath()`: Der Ordner gehört nur dieser Aufgabe und verschwindet danach. Er liegt im
  Container im Arbeitsspeicher und fasst höchstens 64 MB.
- Bis das Ergebnis anfängt, dürfen Warten und Rechnen zusammen höchstens 90 Sekunden dauern. Wer nach 30 Sekunden noch
  wartet, bekommt 503. Bleibt danach 90 Sekunden lang das nächste Stück aus, bricht die Toolbox die Antwort ab.
- Vor einem Schritt, der viel Speicher braucht, gibt `WorkerProgram.ReleaseMemory()` freien an das System zurück.
- Kestrel nimmt höchstens 30 MB an. Für mehr braucht die Route `RequestSizeLimitAttribute`, etwas über
  `MaxInputBytes`, damit der eigene Text ankommt.

Vollständiges Beispiel: `ImageConverter.cs` und `Worker.cs` in `src/Modules/Toolbox.Bilder`.

### Seite

Sie wird in `src/Toolbox.Web` gebaut, ihre deutschen Texte stehen in der `de.json` dort. Leiste, Reiter und
Adressen entstehen aus der Seite selbst, einzutragen ist nichts.

`src/Toolbox.Web/Pages/Groesse.razor`:

```razor
@page "/bilder/groesse"
@attribute [ToolPage("bilder", "Size", 1)]

<PageTitle>@T($"Picture size") – Toolbox</PageTitle>
<h1>@T($"Resize pictures")</h1>
```

- **`[ToolPage]`** nennt Bereich, Reiter und Reihenfolge. Reiter erscheinen erst ab zwei Seiten im Bereich.
- **Adresse:** genau eine je Seite. Die erste Seite eines Bereichs liegt unter seiner Adresse (`/bilder`), jede weitere
  direkt darunter, nur mit `a-z`, `0-9` und `-`. Passt etwas nicht, nennt der Test `The_real_pages_are_valid` die Seite.
- **Bereiche** stehen in `src/Toolbox.Web/Areas.cs`, auch solche ohne Seite; die zeigt die Leiste noch nicht. Ein neuer
  Bereich ist dort eine Zeile, der Kern liefert seine Adressen dann mit aus.
- **Zustand**, der einen Seitenwechsel überstehen soll, gehört in eine eigene Klasse mit `IPageState`, wie `ImageQueue`.
  Sie ist von selbst als Dienst angemeldet (`@inject`), und beim Abmelden läuft ihr `ClearAsync`. Dort alles entfernen,
  was der Nächste an diesem Browser nicht sehen darf.
- **Stil** liegt daneben in `Groesse.razor.css` und gilt nur für diese Seite. Für Links aus `NavLink` und anderen
  Komponenten `::deep` davor setzen. Farben und Knöpfe kommen aus `wwwroot/app.css`.
- **Skript** liegt daneben in `Groesse.razor.js`, mit `export` vor jeder Funktion, und wird erst mit der Seite geladen.
  Ohne `try` meldet der Build einen Fehler. Oben in die Seite gehören `@implements IAsyncDisposable` und
  `@inject IJSRuntime JS`, unten hin:

```razor
@code {
    private IJSObjectReference? _module;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;
        try
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", "./Pages/Groesse.razor.js");
        }
        catch (JSException)
        {
            // Hier der Seite sagen, dass etwas fehlt.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is not null)
            await _module.DisposeAsync();
    }
}
```

Skript und Stil direkt in der Seite (`<script>`, `<style>`, `style="…"`) sperrt die Content Security Policy.
