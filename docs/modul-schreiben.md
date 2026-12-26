# Ein Modul schreiben

Ein Modul ist eine Bibliothek in einem eigenen Ordner. Die Toolbox lädt sie beim Start und
hängt ihre Routen unter `/api/<id>` ein, immer mit Anmeldepflicht. Das Beispiel heißt `hallo`.

**Module haben die vollen Rechte der Toolbox.** Sie können alle Daten lesen, auch die
anderer Module. Nur Code einbinden, dem du vertraust. Module können auch im eigenen Prozess laufen, abgeschottet vom Kern;
das ist noch im Aufbau und steht in [modul-vertrag.md](modul-vertrag.md).

**Schneller mit Skript:** Es legt Projekt und Tests an und trägt das Modul in `Toolbox.slnx` ein. Mit Claude Code
übernimmt das der Skill `/neues-modul`.

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link
```

Von Hand gehört außer den Schritten unten nur das Projekt in `Toolbox.slnx` dazu. Tests und Image nehmen jedes Projekt
unter `src/Modules`; die ID ist dabei der Projektname ohne `Toolbox.` in Kleinbuchstaben.

## Regeln

- Die ID besteht aus `a-z` und `0-9` und beginnt mit einem Buchstaben.
- Die ID ist gleich dem **Ordnernamen**.
- Reserviert sind `me`, `modules`, `tokens`, `connect`, `share` und `core`.
- Je Modul genau eine **öffentliche** Klasse mit `IModule` und **parameterlosem Konstruktor**.
- Kein `AllowAnonymous`, sonst wird das Modul nicht eingehängt. Was ohne Anmeldung gehen soll, gehört in
  [öffentliche Routen](#öffentliche-routen).
- MCP-Werkzeuge sind freiwillig, siehe [MCP-Werkzeuge](#mcp-werkzeuge). `MapTools` gehört aber immer dazu, ohne
  Werkzeuge bleibt es leer. **Ältere eigene Module** ohne `MapTools` brauchen einen neuen Build, sonst werden sie
  übersprungen.
- Endpunktnamen (`WithName`) müssen über alle Module eindeutig sein, am besten mit der
  Modul-ID beginnen: `hallo-gruss`. Bei einem doppelten Namen oder einem unbekannten
  Routen-Constraint wird das Modul nicht eingehängt.
- Kein `IHostedService` und kein `AddHostedService`, auch nicht über eine Bibliothek, sonst
  wird das Modul abgelehnt. Für Hintergrundarbeit gibt es nur `ICleanupTask`.
- Liegt dieselbe ID in zwei Modulpfaden, startet die Toolbox nicht. Das gilt nur für
  aktivierte Module (`Modules__Enabled`).
- Ein fehlerhaftes Modul wird übersprungen. `/api/modules` nennt den Grund, aber nur mit Browser-Sitzung.
- Module rufen sich nicht gegenseitig auf.

## 1. Projekt anlegen

Im Ordner der Toolbox, damit die gemeinsamen Build-Einstellungen gelten.

`src/Modules/Toolbox.Hallo/Toolbox.Hallo.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <!-- Vertrag, EF Core und SQLite kommen aus dem Kern; "native" hält die SQLite-Bibliotheken draußen. -->
  <ItemGroup Condition="'$(EfTools)' != 'true'">
    <ProjectReference Include="..\..\Toolbox.Abstractions\Toolbox.Abstractions.csproj" Private="false" ExcludeAssets="runtime;native" />
  </ItemGroup>

  <!-- Nur für "dotnet ef", siehe unten. -->
  <PropertyGroup Condition="'$(EfTools)' == 'true'">
    <OutputPath>bin\ef\</OutputPath>
  </PropertyGroup>
  <ItemGroup Condition="'$(EfTools)' == 'true'">
    <ProjectReference Include="..\..\Toolbox.Abstractions\Toolbox.Abstractions.csproj" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

`Private="false"` und `ExcludeAssets` sorgen dafür, dass der Vertrag nicht in den
Modulordner kopiert wird.

## 2. Modul schreiben

`src/Modules/Toolbox.Hallo/HalloModule.cs`:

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
        => group.MapGet("/", (ICurrentUser user) => $"Hallo {user.Name}");

    public void MapTools(ModuleTools tools)
        => tools.Read("hallo_gruss", "Begrüßt den Nutzer.", (ICurrentUser user) => $"Hallo {user.Name}");
}
```

`ICurrentUser` liefert ID und Name des angemeldeten Nutzers. Ein API-Token muss das Modul
nennen (`"modules": ["hallo"]`), sonst antwortet die Route mit 403.

Wer das Modul benutzen darf und ob es an ist, legt ein Admin auf der Seite „Module“ fest. Der Kern prüft das vor jeder
Anfrage, das Modul merkt davon nichts: ohne Zugriff 403, abgeschaltet 404, und Agenten sehen die Werkzeuge nicht. Solange es
abgeschaltet ist, läuft auch sein `ICleanupTask` nicht.

## 3. Ablegen und starten

```bash
dotnet publish src/Modules/Toolbox.Hallo -c Release -o <modulordner>/hallo
```

`<modulordner>` ist der Ordner, der im Container unter `/modules` eingebunden ist
(nur lesend reicht). Er darf je Unterordner nur eine `*.deps.json` enthalten. Danach:

```bash
docker restart toolbox
curl -H "Authorization: Bearer $TBX_TOKEN" https://toolbox.example.com/api/hallo/
```

Das ist der Weg für eigene Module. Wer das Image selbst baut, braucht ihn nicht: Alles unter `src/Modules` ist darin
schon enthalten. Ein eigenes Modul, das nicht ins Image soll, gehört deshalb in einen anderen Ordner der Toolbox, etwa
`eigene/Toolbox.Hallo`; der Pfad zu `Toolbox.Abstractions` in der Projektdatei heißt dann
`..\..\src\Toolbox.Abstractions\…`. Liegt dieselbe ID im Image und unter `/modules`, startet die Toolbox nicht.

## MCP-Werkzeuge

Den MCP-Server stellt der Kern, mit einer Adresse für alle Module ([Einrichtung](mcp.md)). Er kümmert sich um Port,
erlaubte Adressen, Tokens, Rechte und Fehlertexte. Ein Modul hängt in `MapTools` nur seine Werkzeuge ein und bringt
selbst kein MCP-Paket mit:

```csharp
tools.Read("hallo_list", "Listet die Grüße des Nutzers.",
    (GrussService gruesse, CancellationToken ct) => gruesse.ListAsync(ct));
tools.Write("hallo_delete", "Löscht einen Gruß endgültig.",
    ([Description("ID aus hallo_list")] Guid id, GrussService gruesse, CancellationToken ct) => gruesse.DeleteAsync(id, ct),
    destructive: true);
```

- Namen: `a-z`, `0-9` und `_`, höchstens 64 Zeichen, beginnend mit `<id>_`.
- `Read` ändert nichts. Alles andere ist `Write`; Agenten mit Leserecht sehen es nicht.
- Dienste und `CancellationToken` kommen vom Kern, alle übrigen Parameter vom Agenten. Was ein Parameter
  bedeutet, sagt `[Description]`.
- Mit einer `RejectedException` ablehnen: Der Agent bekommt den Text, eine Route Problem Details mit dem
  passenden Status. Bei jeder anderen Ausnahme erfährt er nur, dass etwas schiefging.
- Regeln in einen Dienst legen, den Routen und Werkzeuge benutzen, wie `SnippetService`.

## Öffentliche Routen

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

## Datenbank

Alle Module teilen sich eine SQLite-Datei. Jedes hat seinen eigenen `DbContext` und eigene
Migrationen; der Kern führt sie beim Start aus. Die Tabellen bekommen das Präfix `<id>_`.

`src/Modules/Toolbox.Hallo/HalloDbContext.cs`:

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

Migration erzeugen. `EfTools=true` legt für `dotnet ef` alle Bibliotheken neben das Modul;
das letzte `restore` stellt den normalen Zustand wieder her.

```bash
dotnet tool restore
EfTools=true dotnet restore src/Modules/Toolbox.Hallo
EfTools=true dotnet ef migrations add Initial -p src/Modules/Toolbox.Hallo
dotnet restore src/Modules/Toolbox.Hallo
```

Dabei beachten:

- Nutzer-ID aus `ICurrentUser` speichern, ohne Fremdschlüssel auf Tabellen des Kerns.
  Jede Abfrage nach ihr filtern.
- Nur auf eigene Tabellen zugreifen.
- IDs mit `Guid.CreateVersion7()`, Zeiten als `DateTime` in UTC aus `TimeProvider`,
  kein `DateTimeOffset` (SQLite kann danach nicht sortieren).
- Fehler als Problem Details. Keine Inhalte und Tokens loggen.

## Regelmäßig aufräumen

Eine Klasse mit `ICleanupTask` führt der Kern beim Start und dann stündlich aus. Das ist der
einzige Weg für Hintergrundarbeit.

Jede Aufgabe hat **10 Minuten**. Danach wird `ct` abgebrochen, ein Fehler geloggt, und die
übrigen Aufgaben laufen weiter. Solange sie nicht fertig ist, wird sie nicht erneut gestartet.

`src/Modules/Toolbox.Hallo/HalloCleanup.cs`:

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

Bei `AddSingleton` erzeugt der Kern dafür eine **eigene Instanz**, getrennt von der im
Container. Gemeinsamen Zustand deshalb in einen eigenen Dienst legen.

## Eigene Pakete

Ein Modul darf eigene NuGet-Pakete mitbringen; die Version steht in
`Directory.Packages.props`. ASP.NET Core, `Microsoft.Extensions.*`, `Microsoft.OpenApi`,
EF Core und SQLite kommen immer aus dem
Kern, also keine neuere Version als er verlangen.

Bringt ein Paket Bibliotheken in C mit, landen im Image nur die des Zielsystems. Stürzt so eine Bibliothek ab oder braucht viel Speicher, reißt sie die ganze
Toolbox mit; dann gehört sie in einen eigenen Prozess.

**Schwere Aufgaben** nimmt der Kern dafür entgegen. Schwer ist eine, wenn sie mehr als etwa 100 MB braucht, länger als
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
        TooLarge = "Die Datei ist zu groß. Erlaubt sind 30 MB.",
        TooSlow = "Das Verkleinern dauert zu lange.",
        Failed = "Das Bild ließ sich nicht verkleinern.",
    }, ct));
```

Das Programm läuft im eigenen Prozess, ohne `Toolbox.Abstractions`, Dienste und Einstellungen:

```csharp
internal static class Verkleinern
{
    public static int Main(string[] args) => WorkerProgram.Run(args, (own, data, result) =>
    {
        if (data.Count == 0)
            throw new WorkerException("Die Datei ist leer.");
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

## Seite auf der Webseite

Nur nötig, wenn das Modul im Browser bedienbar sein soll, und nur für Module im Ordner der Toolbox: Die Seite wird in
`src/Toolbox.Web` übersetzt. Leiste, Reiter und Adressen entstehen aus der Seite selbst, einzutragen ist nichts.

`src/Toolbox.Web/Pages/Groesse.razor`:

```razor
@page "/bilder/groesse"
@attribute [ToolPage("bilder", "Größe", 1)]

<PageTitle>Bildgröße – Toolbox</PageTitle>
<h1>Bildgröße ändern</h1>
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
