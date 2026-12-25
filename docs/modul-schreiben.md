# Ein Modul schreiben

Ein Modul ist eine Bibliothek in einem eigenen Ordner. Die Toolbox lädt sie beim Start und
hängt ihre Routen unter `/api/<id>` ein, immer mit Anmeldepflicht. Das Beispiel heißt `hallo`.

**Module haben die vollen Rechte der Toolbox.** Sie können alle Daten lesen, auch die
anderer Module. Nur Code einbinden, dem du vertraust.

**Schneller mit Skript:** Es legt Projekt und Tests an und trägt das Modul überall ein. Mit Claude Code
übernimmt das der Skill `/neues-modul`.

```bash
dotnet run .claude/skills/neues-modul/scripts/modul.cs -- neu Links Link --image
```

Von Hand gehört außer den Schritten unten noch dazu: das Projekt in `Toolbox.slnx`, für Tests ein
`ModuleProject` in `tests/Toolbox.Tests/Toolbox.Tests.csproj` und die ID in `tests/Toolbox.Tests/ModuleFolders.cs`.

## Regeln

- Die ID besteht aus `a-z` und `0-9` und beginnt mit einem Buchstaben.
- Die ID ist gleich dem **Ordnernamen**.
- Reserviert sind `me`, `modules`, `tokens`, `connect` und `core`.
- Je Modul genau eine **öffentliche** Klasse mit `IModule` und **parameterlosem Konstruktor**.
- Kein `AllowAnonymous`, sonst wird das Modul nicht eingehängt.
- Mindestens ein MCP-Werkzeug, siehe [MCP-Werkzeuge](#mcp-werkzeuge). **Ältere eigene Module** brauchen dafür
  `MapTools` und einen neuen Build, sonst werden sie übersprungen.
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

Soll das Modul fest ins Image, den `RUN`-Befehl der Build-Stufe im `Dockerfile` um eine Zeile
ergänzen (und an die Zeile davor ` \` anhängen):

```dockerfile
 && dotnet publish src/Modules/Toolbox.Hallo -c Release -o /out/app/modules/hallo
```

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

Bringt ein Paket Bibliotheken in C mit, im `Dockerfile` nur die des Zielsystems ausliefern:
`-a $TARGETARCH --no-self-contained`. Stürzt so eine Bibliothek ab oder braucht viel Speicher, reißt sie die ganze
Toolbox mit; dann gehört sie in einen eigenen Prozess, siehe `src/Modules/Toolbox.Bilder/ImageConverter.cs`.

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
