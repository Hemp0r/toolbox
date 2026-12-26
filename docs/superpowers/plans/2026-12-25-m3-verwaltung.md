# M3 Installieren, Aktualisieren, Entfernen, Sichern, Rollen: Bauplan

> **Für Agenten:** Mit superpowers:subagent-driven-development oder superpowers:executing-plans Aufgabe für Aufgabe umsetzen. Schritte sind abhakbar.

**Ziel:** Ein Admin installiert, aktualisiert und entfernt Module im Betrieb. Geht etwas schief, laufen alte Version und alte Daten weiter.

**Aufbau:** Ein `ModuleInstaller` arbeitet im Hintergrund immer nur einen Auftrag ab. Er bereitet das Paket in einem Nebenordner vor, hält dann über `ModuleProcesses` die Anfragen an, sichert, migriert, probiert die neue Version aus und schaltet um. `state.json` ist
der einzige Ort, an dem „installiert“ steht: Wer sie zuletzt umbenennt, hat umgeschaltet. Katalog, Routen und Werkzeuge lassen sich dafür im Betrieb ändern.

**Technik:** .NET 11, ASP.NET Core, EF Core mit SQLite, `System.IO.Compression`, `System.Formats.Tar`, Blazor WASM, xUnit v3, bUnit. Keine neuen Pakete.

**Entwurf:** [Modul-Plattform](../specs/2026-12-25-modul-plattform-design.md), Abschnitte „Das Paket“, „Versionen“, „Zugriff und Rollen“, „Verwaltung“ und „Sicherung“. Dieser Plan ist **PR 3 von 5**.

**Branch:** `feat/modul-verwaltung`, vom Stand von PR 2 abgezweigt. Gebaut und geöffnet wird erst, **nachdem PR 2 gemergt ist**; vorher `origin/main` hineinholen.

## Grenzen

- Texte deutsch, per Du. Warnungen sind Fehler. Das Repository ist öffentlich: keine echten Namen und Adressen, in Beispielen `example.com`.
- **Ohne Zutun ändert sich nichts.** Hochladen ist aus, im Image liegt noch kein Paket. `/data/modules` entsteht erst mit der ersten Installation.
- Der Kern folgt in Ordnern von Modulen keinen Verknüpfungen und öffnet `module.db` nie mit SQLite: Die Datei schreibt das Modul, und ein Fehler in SQLite träfe sonst den Kern.
- Installieren, Hochladen, Aktualisieren, Zurück, Entfernen, Daten löschen und Ausgabe lesen: nur Admins, nur mit Browser-Sitzung (`AuthSetup.AdminPolicy`).
- Paket höchstens 200 MB, entpackt samt Nachgeladenem 1 GB, 10.000 Dateien. Upload in Stücken von 20 MB.
- **Nicht in diesem PR,** auch nicht als Platzhalter: Webseite der Module (PR 4), Snippets im Image und sein Umzug (PR 5), der Katalog.
- Nie mergen, kein Auto-Merge.

## Abweichungen vom Entwurf

Freigegeben am 25.12.2026. Aufgabe 1 trägt sie in den Entwurf ein.

1. **Paketordner heißt `packages/<version>-<12 Zeichen Prüfsumme>/`** statt `packages/<version>/`. Das Image bringt dieselbe Version wöchentlich mit neuem Inhalt. Mit gleichem Namen müsste der Kern den laufenden Ordner überschreiben, und ein Abbruch mittendrin zerstörte ihn.
2. **Pakete aus dem Image tauscht der Kern gleich nach dem Start aus,** im Hintergrund, nicht davor. Bis dahin antwortet die alte Version. So hält auch hier kein Modul den Start auf.
3. **Gesichert wird durch Kopieren, während das Modul steht.** Schläft es, merkt das niemand. Läuft es 25 Stunden durch, hält der Kern es für die Kopie kurz an; Anfragen warten solange.
4. **Nach „Zurück auf 1.3.2“** spielt der Kern 1.4.0 nicht von selbst wieder ein, auch wenn sie im Image liegt. Sie steht als verfügbar da, erst eine höhere kommt wieder von allein.
5. **Die API der Module in `/docs` kommt mit PR 5.** Dort laufen Skripte mit der Sitzung des Nutzers, die Texte eines Moduls brauchen also eine eigene Prüfung. Erst mit Snippets gibt es ein Modul, das dort jemand vermisst.

**Festgelegt, wo der Entwurf es offen lässt:**

- Installieren läuft als Auftrag: Die Route antwortet mit 202, die Seite fragt alle 2 Sekunden nach. Cloudflare bricht Anfragen nach 100 Sekunden ab, eine Migration darf 10 Minuten dauern.
- Der Admin bestätigt genau das, was er gesehen hat: Die Anfrage nennt die Prüfsumme aus der Vorschau. Ist das Paket inzwischen ein anderes, kommt 409.
- Die Prüfsumme gilt dem Inhalt (sortierte Pfade mit SHA-256 je Datei), nicht der ZIP. Zeitstempel ändern sie nicht.
- Ein installiertes Paket ohne Eintrag in `core_modules` hat keine Nutzer. Bei Modulen im Kern bleibt es bei „alle“.
- Eine Rolle vergibt der Admin wie den Zugriff an Nutzer und Gruppen. Zugriff gibt sie nicht. Der Kern schickt nur Rollen mit, die das laufende Manifest kennt.

## Worauf beim Prüfen achten

1. Der Server stirbt an einer beliebigen Stelle des Updates, auch zwischen Migration und Umschalten: Nach dem Start laufen alte Version und alte Daten (Aufgabe 4).
2. Unter Last wird aktualisiert: Keine Anfrage bekommt einen Fehler, solange es unter 30 Sekunden dauert, und keine erreicht danach noch die alte Version (Aufgaben 2 und 4).
3. Das Modul legt statt `module.db` eine Verknüpfung auf `/data/toolbox.db` oder eine Pipe an: Sichern, Zurückspielen und Löschen fassen das Ziel nicht an und bleiben nicht hängen (Aufgabe 3).
4. Die Platte ist beim Sichern, Entpacken oder Zurückspielen voll: Nichts gilt als fertig, was es nicht ist, und nach dem Aufräumen geht es weiter (Aufgaben 3 und 4).
5. Zwei Admins, ein Doppelklick oder ein abgelaufener Upload: Es gibt einen Auftrag, der Zweite bekommt 409 mit einem verständlichen Satz (Aufgabe 6).
6. Ein Modul wird abgeschaltet oder entfernt, während jemand auf seinen Start wartet: Es läuft danach nicht weiter (Aufgabe 2).

## Dateien

| Datei | Aufgabe |
|---|---|
| `src/Toolbox.Host/Packages/ModuleState.cs` neu | `state.json` lesen und sicher schreiben |
| `src/Toolbox.Host/Packages/PackageContent.cs` neu | Prüfsumme über den Inhalt |
| `src/Toolbox.Host/Packages/ZipDirectory.cs` neu | Einträge zählen, bevor .NET sie alle lädt |
| `src/Toolbox.Host/Packages/PackageDownloads.cs` neu | Programme nachladen und entpacken |
| `src/Toolbox.Host/Packages/PackageStore.cs` neu | Nebenordner, Upload in Stücken, Pakete im Image, Vorschau |
| `src/Toolbox.Host/Packages/ModuleInstaller.cs` neu | die Aufträge: Installieren, Aktualisieren, Zurück, Entfernen |
| `src/Toolbox.Host/Packages/InstallRecovery.cs` neu | nach einem Abbruch den alten Stand herstellen |
| `src/Toolbox.Host/Packages/ImageUpdates.cs` neu | nach dem Start neuere Pakete aus dem Image einspielen |
| `src/Toolbox.Host/Processes/ModuleHold.cs` neu | ein Modul anhalten und daran arbeiten |
| `src/Toolbox.Host/Processes/ModuleBackups.cs` neu | `module.db` sichern und zurückspielen |
| `src/Toolbox.Host/Modules/ModuleEndpointSource.cs` neu | Routen, die im Betrieb kommen und gehen |
| `src/Toolbox.Host/Modules/ModuleRoles.cs` neu | Rollen eines Nutzers |
| `src/Toolbox.Host/Endpoints/PackageEndpoints.cs` neu | die Routen der Verwaltung |
| `src/Toolbox.Web/Components/{ModuleCard,InstallDialog,PackageUpload}.razor` neu | die Seite „Module“ |

Testbefehl: `dotnet build && dotnet test --no-build --project tests/Toolbox.Tests --filter-class "*<Klasse>" | grep -v '^{'`

## Aufgabe 1: Zustand, Prüfsumme, Reste aus PR 2

**Dateien:** neu `ModuleState.cs`, `PackageContent.cs`, `ZipDirectory.cs`; ändern `InstalledModules.cs`, `ModulePackage.cs`, `ModuleManifest.cs`, `Maintenance/CleanupService.cs`, `Processes/ModuleProcesses.cs`, der Entwurf, `.github/module-testen.py`, `TestPackages.cs`; Test neu
`ModuleStateTests.cs`, erweitern `ModulePackageTests.cs`, `ModuleManifestTests.cs`, `ModuleCleanupTests.cs`

**Liefert:**

```csharp
public sealed record InstalledVersion(string Version, PackageSource Source, string Content)
{
    public string FolderName { get; }          // "1.4.0-3f9a0c11d2e4"
}
public enum DataBefore { None, Unchanged, Backup }
/// Steht nur während eines Auftrags da. Findet der Kern es beim Start, wurde er abgebrochen.
public sealed record PendingChange(InstalledVersion To, DataBefore Data, string? Backup);
public sealed record ModuleState(
    InstalledVersion? Current, InstalledVersion? Previous, string? SkippedVersion, bool Removed, PendingChange? Pending)
{
    public static ModuleState? Read(string moduleFolder);                 // null: keine Datei; PackageException: nicht lesbar
    public void Write(string moduleFolder);                               // state.json.tmp, Flush(true), umbenennen
}
public static class PackageContent { public static Task<string> HashAsync(string folder, CancellationToken ct); }   // 64 Zeichen
internal static class ZipDirectory { public static void Check(Stream zip, int maxEntries); }                        // PackageException
// InstalledModule bekommt State dazu; PackageFolder und DescriptionFile richten sich nach State.Current.FolderName
```

- [ ] Den Entwurf an den fünf Stellen unter „Abweichungen vom Entwurf“ ändern.
- [ ] Tests, zuerst rot:
  - `State_survives_a_round_trip`, `Broken_state_names_the_reason`, `Unknown_fields_are_ignored`, `Write_leaves_the_old_state_when_the_disk_is_full` (Ziel ist ein Ordner ohne Schreibrecht).
  - `Hash_ignores_timestamps_and_order`, `Hash_changes_with_name_and_content` (auch `a/b` mit Inhalt `c` gegen `a` mit Inhalt `b/c`).
  - `Too_many_entries_are_refused_before_reading_them`: ZIP mit 500.000 leeren Einträgen, dabei wächst `GC.GetAllocatedBytesForCurrentThread` um weniger als 5 MB. Dazu eine ZIP, deren Schluss nur 5 Einträge angibt, und eine im Format ZIP64: beide abgelehnt.
  - `Null_dataVersion_is_refused` (`"dataVersion": null`, ebenso `cleanupHours`).
  - `Failed_cleanup_is_repeated_after_an_hour`: `_cleaned` erst nach Erfolg setzen.
  - `Long_answer_does_not_reach_the_log`: ID und Version aus `/_toolbox/info` auf 100 Zeichen gekürzt.
- [ ] Umsetzen. `ZipDirectory` sucht den Schluss der ZIP in den letzten 65.557 Bytes, geht das Verzeichnis selbst Eintrag für Eintrag durch und hört bei `maxEntries + 1` auf. `InstalledModules.Load` überspringt Ordner, die mit einem Punkt beginnen, ohne Warnung und liefert
      entfernte Module (`Removed`) nicht mit.
- [ ] `TestPackages` und `module-testen.py` auf das neue Format umstellen. Alle Tests grün. Commit: `feat: Zustand und Prüfsumme installierter Module`.

## Aufgabe 2: Katalog, Routen und Prozesse im Betrieb ändern

**Dateien:** neu `ModuleHold.cs`, `ModuleEndpointSource.cs`; ändern `ModuleCatalog.cs`, `ModuleMapper.cs`, `ModuleProcesses.cs`, `ModuleForwarder.cs`, `ModuleCalls.cs`, `McpTools.cs`, `ModuleIntroducer.cs`, `ModuleAdministration.cs`, `ModuleAccess.cs`; Test neu `ModuleHoldTests.cs`,
`ModuleChangesTests.cs`

**Liefert:**

```csharp
// ModuleCatalog: Entries ist danach eine Momentaufnahme, getauscht statt geändert
public ModuleEntry? Find(string id);
public void Set(ModuleEntry entry);            // neu oder ersetzt; eine ID im Kern: InvalidOperationException
public void Remove(string id);

// McpTools
public void Set(InstalledModule module, IReadOnlyList<ModuleToolInfo> tools);   // ersetzt die bisherigen in einem Schritt
public void Remove(string moduleId);

// ModuleProcesses: nimmt die ID, nicht mehr das Modul. Welche Version gilt, steht erst beim Start fest.
public Task<ModuleLease> AcquireAsync(string moduleId, CancellationToken ct);
public void SetEnabled(string moduleId, bool enabled);          // aus: beendet, und niemand weckt es mehr
/// Neue Anfragen warten. Laufende haben 30 Sekunden, dann endet der Prozess.
public Task<ModuleHold> HoldAsync(string moduleId, CancellationToken ct);

public sealed class ModuleHold : IAsyncDisposable               // Dispose lässt die Wartenden weiter
{
    public Task PrepareDataAsync(InstalledModule module, CancellationToken ct);    // migrate, wenn der Stand kleiner ist
    public Task<ModuleInfo> TryAsync(InstalledModule module, CancellationToken ct); // startet, prüft, beendet wieder
}
```

- [ ] `ModuleHoldTests` mit `FakeLauncher` und gestellter Uhr, zuerst rot:
  - `New_requests_wait_until_the_hold_ends` und starten danach die **neue** Version: Im Katalog steht inzwischen eine andere, `Served[^1]` nennt sie.
  - `Running_requests_get_thirty_seconds`: Nach 29 Sekunden läuft der Prozess noch, nach 30 endet er. Der Aufrufer bekommt 503 „„A“ wird gerade aktualisiert. Versuch es gleich noch einmal.“ mit `Retry-After`, nicht „abgestürzt“.
  - `Waiting_longer_than_thirty_seconds_is_503_with_retry_after`, `Second_hold_waits_for_the_first`, `Hold_ends_a_start_in_progress`.
  - `Disabled_module_is_not_woken_by_waiting_callers`: Zehn warten auf den Start, `SetEnabled(false)`; danach läuft kein Prozess, alle bekommen 404. Nach `SetEnabled(true)` geht es wieder.
  - `Shutdown_during_a_hold_ends_everything`.
- [ ] `ModuleChangesTests` über `ToolboxFactory`: `Module_added_at_runtime_answers` (vorher 404, danach 200, ohne Neustart), `Removed_module_answers_404`, `Tools_follow_the_module`, `Core_module_cannot_be_replaced`, `Access_rules_apply_to_a_new_module` (401 ohne Anmeldung, 403 ohne
      Zugriff), `Package_without_rules_belongs_to_nobody`.
- [ ] `Open_stream_ends_when_the_toolbox_stops`: Ein Stream ohne Länge endet mit `ApplicationStopping`, statt das Beenden 30 Sekunden aufzuhalten.
- [ ] Umsetzen. `ModuleEndpointSource : EndpointDataSource` meldet Änderungen über sein `IChangeToken`; der Handler schlägt das Modul bei jeder Anfrage im Katalog nach. `ModuleLease` bekommt ein `CancellationToken Ending`, das der Hold nach 30 Sekunden auslöst. `ToolboxFactory` und
      `module-testen.py` tragen für ihre Pakete einen Eintrag in `core_modules` ein.
- [ ] Alle Tests grün, `ModuleHoldTests` achtmal hintereinander. Commit: `feat: Module im Betrieb tauschen`.

## Aufgabe 3: Sicherung der Moduldaten

**Dateien:** neu `ModuleBackups.cs`; ändern `Data/Backups.cs` (Namen und Aufräumen gemeinsam nutzen), `ModuleData.cs`, `ModuleProcesses.cs`, `CleanupService.cs`; Test neu `ModuleBackupTests.cs`

**Liefert:**

```csharp
public sealed class ModuleBackups
{
    // Nur innerhalb eines Holds oder beim Start vor "migrate": Dann läuft kein Prozess, der die Datei gerade ändert.
    public string? Create(InstalledModule module, string prefix);     // Dateiname; null: noch keine Daten
    public void Restore(InstalledModule module, string name);
    public bool IsDue(InstalledModule module);                        // geändert und letzte tägliche älter als 24 Stunden
    public void DeleteAll(string moduleId);
}
```

- Ziel ist `/data/backups/<id>/<prefix>-yyyyMMdd-HHmmss.db`, sieben je Präfix (`daily`, `pre-migration`). Liegen neben `module.db` eine `-wal` oder `-journal`, etwa nach einem Absturz, kommen sie unter demselben Namen mit. Eine Sicherung ohne sie wäre unvollständig.
- Kopiert wird in eine `.tmp`, dann umbenannt, die `.db` zuletzt. Zurückgespielt ebenso; davor verschwinden `-wal`, `-shm` und `-journal` der jetzigen Datei.

- [ ] Tests, zuerst rot:
  - `Backup_and_restore_bring_back_every_note`, `Backup_after_a_crash_is_complete` (Prozess hart beendet, Notiz steht nur in der `-wal`).
  - `Link_or_pipe_is_refused` als Theorie: `module.db`, `module.db-wal` und der Ordner `data` je als Verknüpfung auf eine fremde Datei, `module.db` als Pipe (`mkfifo`). Die fremde Datei bleibt gleich, nichts davon landet in der Sicherung, nach 5 Sekunden ist der Aufruf fertig.
  - `Failed_copy_leaves_no_backup`, `Keeps_seven_of_each`.
  - `Daily_backup_does_not_wake_the_module`, `Nothing_changed_nothing_saved`, `Busy_module_is_paused_after_25_hours`: Davor bleibt es in Ruhe. Während der Pause wartet eine Anfrage und wird beantwortet.
  - `Older_database_is_backed_up_and_migrated`: Stand 1 im Ordner, das Paket erwartet 2. Der nächste Aufruf sichert mit `pre-migration`, migriert und antwortet. Scheitert `migrate`, liegt danach wieder Stand 1 da.
- [ ] Umsetzen, Tests grün. Commit: `feat: Moduldaten sichern`.

## Aufgabe 4: Installieren, Aktualisieren, Zurück, Entfernen

**Dateien:** neu `PackageStore.cs`, `ModuleInstaller.cs`, `InstallRecovery.cs`, `ImageUpdates.cs`; ändern `Program.cs`, `ProcessSetup.cs`, `Dockerfile` (`Modules__Packages=/app/packages`, leerer Ordner); Test neu `ModuleInstallerTests.cs`, `InstallRecoveryTests.cs`, `ImageUpdatesTests.cs`

**Liefert:**

```csharp
/// Geprüft und entpackt, aber noch nicht installiert.
public sealed record PreparedPackage(string Folder, ModuleManifest Manifest, PackageSource Source, string Content);

public sealed class PackageStore
{
    public Task<PreparedPackage> PrepareAsync(string zipFile, PackageSource source, CancellationToken ct);
    public IReadOnlyList<ImagePackage> Image { get; }                 // gelesen beim Start; fehlerhafte nur im Log
}
public sealed record ImagePackage(string File, ModuleManifest Manifest, string Content);

public enum JobStep { Preparing, Downloading, Waiting, BackingUp, Migrating, Starting }
public sealed record InstallJob(string ModuleId, string? Version, JobStep Step, string? Error, bool Done);

public sealed class ModuleInstaller : BackgroundService
{
    public InstallJob? Job { get; }                                   // der laufende oder letzte
    // Alle werfen RejectedException 409, wenn schon einer läuft.
    public void Install(PreparedPackage package, ModuleRules rules);
    public void Update(PreparedPackage package);
    public void GoBack(string moduleId);
    public void Remove(string moduleId, bool deleteData);
}
public static class InstallRecovery { public static void Run(string modulesDirectory, string backupDirectory, ILogger logger); }
```

**Ablauf** (der Entwurf unter „Ablauf eines Updates“, hier mit dem, was auf der Platte steht):

| Schritt | Danach auf der Platte | Stirbt der Server jetzt |
|---|---|---|
| Entpacken und nachladen in `.neu/<guid>/` | nur der Nebenordner | `.neu` wird beim Start geleert |
| nach `packages/<version>-<prüfsumme>/` umbenennen | ein Ordner, auf den nichts zeigt | wird beim Start gelöscht |
| Hold; Sicherung, wenn `dataVersion` steigt; `Pending` schreiben | `Current` ist noch die alte | Sicherung zurück, `Pending` weg |
| `migrate`, neue Version ausprobieren, Beschreibung daneben legen | wie davor | wie davor |
| `state.json` mit neuer `Current`, `Previous` = alte, ohne `Pending` | **umgeschaltet** | die neue läuft |
| Katalog, Werkzeuge, Rollen; Hold endet; ältere Paketordner löschen | aufgeräumt | Reste beim Start gelöscht |

- `DataBefore.None` heißt: Vorher gab es keine Daten. Beim Wiederherstellen verschwindet dann der Ordner `data`, nicht nur `module.db`.
- Die Sicherung legt beim Update der Installer an, denn ihr Name gehört in `Pending`. Nur wenn beim normalen Start ein älterer Stand daliegt (Aufgabe 3), sichert `ModuleProcesses` selbst.
- **Entfernen** schreibt zuerst `Removed` in `state.json` und löscht dann die Pakete. Sollen die Daten mit, benennt es den ganzen Ordner nach `.neu/` um und löscht ihn dort. Ein Abbruch hinterlässt so nie ein halbes Modul.

- [ ] `ModuleInstallerTests` mit `InProcessLauncher`, zuerst rot. Das Testpaket gibt es in mehreren Fassungen (`TestPackages.Zip(version, dataVersion, …)`):
  - `Install_then_use`: Datei in der ZIP, danach 200, Werkzeuge da, Regeln wie angegeben, noch bevor das Modul erreichbar ist.
  - `Update_under_load`: 20 Aufrufer fragen ununterbrochen, dabei 1.0.0 → 1.1.0 mit höherer `dataVersion`. Jede Antwort ist 200, nach der ersten von 1.1.0 kommt keine von 1.0.0 mehr, alle vorher geschriebenen Notizen sind da.
  - `Failed_update_changes_nothing` als Theorie: `migrate` endet mit 1, `migrate` hinterlässt den falschen Stand, die neue Version startet nicht, `/_toolbox/info` nennt eine andere Version, ein Werkzeugname ist ungültig. Danach antwortet die alte Version mit allen Notizen, der Grund steht im
    `Job`, kein Paketordner und kein `Pending` bleiben.
  - `Refused_packages` als Theorie mit je einem Satz: ID eines Moduls im Kern, kleinere Version, gleiche Version mit anderem Inhalt, `dataVersion` kleiner als der Stand in `module.db`, falsche Architektur, fremdes Paket ohne Schutz und ohne `AllowUnprotected`.
  - `Back_to_the_previous_version`: geht bei gleicher `dataVersion`, sonst 409 mit Hinweis auf die Sicherung. Die zurückgenommene steht in `SkippedVersion`.
  - `Remove_keeps_data` (auch nach einem Abbruch zwischen `Removed` und dem Löschen der Pakete), `Remove_with_data_leaves_nothing` (Ordner, Sicherungen, Regeln, Rollen), `Reinstall_finds_the_old_data`.
  - `Only_one_job_at_a_time`, `Disabled_module_stays_off_after_an_update`.
- [ ] `InstallRecoveryTests`: Der Installer bekommt für Tests einen Haken `Action<string>? AfterStep`, der nach jeder Zeile der Tabelle eine Ausnahme wirft, die niemand behandelt. Danach startet eine zweite `ToolboxFactory` auf demselben Ordner. Als Theorie über alle Zeilen, für Neuinstallation und
      Update: Zustand wie in der dritten Spalte, zweimal hintereinander gestartet bleibt er gleich. Fehlt die Sicherung, bleibt das Modul mit Grund aus, statt mit halben Daten zu laufen.
- [ ] `ImageUpdatesTests`: neuere Version kommt von selbst; gleiche Version mit anderem Inhalt wird getauscht, `Previous` bleibt; zusätzliche Rechte oder Downloads warten auf den Admin; entfernte und übersprungene bleiben weg; ältere tut nichts; ein fehlerhaftes Paket hält die übrigen nicht
      auf; die Toolbox antwortet währenddessen.
- [ ] Umsetzen. `InstallRecovery` läuft in `Program.cs` vor `InstalledModules.Load`. Jede Aktion steht mit Nutzer, Modul und Version im Log.
- [ ] Alle Tests grün. Commit: `feat: Module installieren, aktualisieren und entfernen`.

## Aufgabe 5: Programme nachladen

**Dateien:** neu `PackageDownloads.cs`; ändern `PackageStore.cs`, `ModulePackage.cs` (Prüfungen je Eintrag gemeinsam nutzen); Test neu `PackageDownloadsTests.cs`

**Liefert:**

```csharp
public sealed class PackageDownloads(HttpMessageHandler handler, TimeProvider time)
{
    /// reuse: das bisherige Paket. Was dort mit derselben Prüfsumme liegt, wird kopiert statt geladen.
    public Task AddAsync(string packageFolder, ModuleManifest manifest, string arch, long bytesLeft, string? reuse, CancellationToken ct);
}
```

- Weiterleitungen folgt der Kern selbst, höchstens fünf, jede nur zu `https`. Keine Cookies, kein Proxy aus der Umgebung, je Datei 10 Minuten.
- Er bricht ab, sobald mehr als `size` ankommt, und entpackt erst, wenn Größe und SHA-256 stimmen.
- Damit er wiederverwenden kann, was schon da ist, schreibt er `bin/<name>/.sha256`.

- [ ] Tests gegen einen Kestrel mit eigenem Zertifikat, zuerst rot: einzelne Datei, `.zip` und `.tar.gz` landen richtig und sind ausführbar. Abgelehnt werden falsche Prüfsumme, zu lang, zu kurz, Weiterleitung zu `http`, sechs Weiterleitungen, 404, Verknüpfung, Pfad nach außen und Gerätedatei im
      Tar, entpackt zu groß, fehlende Architektur, ein Name, den es in `bin/` schon gibt. Dazu `Unchanged_download_is_not_loaded_again` und `Nothing_is_left_after_a_failure`.
- [ ] Meldungen nennen Name und Host, nie die ganze Adresse: Darin kann ein Zugangsschlüssel stehen.
- [ ] Umsetzen, Tests grün. Commit: `feat: Programme für Module nachladen`.

## Aufgabe 6: Rollen und Routen der Verwaltung

**Dateien:** neu `Data/ModuleRoleGrant.cs`, Migration `Rollen`, `ModuleRoles.cs`, `PackageEndpoints.cs`; ändern `CoreDbContext.cs`, `ModuleAdministration.cs`, `ModuleEndpoints.cs`, `ModuleErrors.cs` (`AddCaller`), `Program.cs`; Test neu `ModuleRolesTests.cs`, `PackageEndpointsTests.cs`

**Liefert:**

| Route | Antwort |
|---|---|
| `GET /api/modules/admin` | wie bisher, dazu je Modul Quelle, Version, vorige, verfügbare, Rollen; Vertrag, Schutz, `allowUpload`, Installierbares, Reste mit Größe, `job` |
| `POST /api/modules/uploads` `{size}` | 201 mit `id`; ein älterer Upload verfällt |
| `PUT /api/modules/uploads/{id}?offset=` | 204; falscher Offset 409 mit dem richtigen in `offset` |
| `POST /api/modules/uploads/{id}/check` | die Vorschau: Manifest, Rechte, Downloads mit Host und Größe, Rollen, was gegenüber jetzt dazukommt, `content` |
| `DELETE /api/modules/uploads/{id}` | 204 |
| `POST /api/modules/{id}/install` `{content, rules}` | 202 |
| `POST /api/modules/{id}/update` `{content}`, `…/back`, `…/remove` `{deleteData}` | 202 |
| `DELETE /api/modules/{id}/data` | 204, nur für entfernte |
| `GET /api/modules/{id}/output` | die letzten 50 Zeilen |

```csharp
public class ModuleRoleGrant { string ModuleId; string Role; GrantKind Kind; string Subject; }   // core_module_roles, Schlüssel: alle vier
public sealed record ModuleRules(bool Enabled, bool Everyone, IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups,
    IReadOnlyDictionary<string, RoleRules>? Roles = null);          // null: unverändert
public sealed record RoleRules(IReadOnlyList<Guid> Users, IReadOnlyList<string> Groups);
public sealed class ModuleRoles { public Task<string> HeaderAsync(ClaimsPrincipal user, InstalledModule module, CancellationToken ct); }
```

- [ ] `ModuleRolesTests`, zuerst rot: Nutzer und Gruppe bekommen ihre Rolle in `Toolbox-Roles`, bei Sitzung, Token und Agent; `HasRole` im Testmodul stimmt. Eine Rolle gibt keinen Zugriff. Gruppen zählen nur mit `Auth:Groups`. Eine Rolle, die es in der neuen Version nicht mehr gibt, ist
      danach gelöscht, eine neue hat niemand. Ein Modul ohne Rollen löst keine zusätzliche Abfrage aus.
- [ ] `PackageEndpointsTests`, zuerst rot:
  - `Every_route_needs_an_admin_session` als Theorie über **alle** Routen: Nutzer 403, Token eines Admins 403, ohne Anmeldung 401, falsche Herkunft 403. Ein zweiter Test vergleicht die Liste mit den angemeldeten Routen unter `/api/modules`, damit keine neue fehlt.
  - `Upload_is_off_by_default` (403 mit Hinweis auf `Modules__AllowUpload`), `Upload_in_parts`, `Upload_continues_after_a_lost_answer`, `Upload_over_200_MB_is_refused` (schon bei `size`), `Upload_expires_after_an_hour`.
  - `Confirmed_content_must_match`: Zwischen Vorschau und Bestätigung ein anderes Paket: 409.
  - `Second_job_is_409`, `Restart_forgets_uploads`, `Output_shows_the_last_lines`.
- [ ] Umsetzen. Alle Tests grün. Commit: `feat: Rollen und Verwaltung über die API`.

## Aufgabe 7: Die Seite „Module“

**Dateien:** neu `ModuleCard.razor`, `InstallDialog.razor`, `PackageUpload.razor`; ändern `Modules.razor`, `ModuleAccessEditor.razor` (Rollen), `Setup.razor` (Zeile zum Schutz), `src/Toolbox.Client/{Models,ToolboxClient}.cs`; Test `ModulesPageTests.cs`, `SetupPageTests.cs`, neu
`InstallDialogTests.cs`

- Aufbau wie die beiden Skizzen im Entwurf. Module im Kern haben nur „Rechte“ und „Abschalten“.
- **Schutz:** „Schutz: Dateien ja · Netz ja · Signale nein“. Fehlt der Schutz der Dateien, steht dort: „Dieser Server kann Module nicht abschotten. Ein Modul kann dann alles lesen und ändern, was die Toolbox kann.“ Derselbe Satz steht im Dialog vor einem fremden Paket.
- Der Browser schickt die Datei über `InputFile` in Stücken von 20 MB und setzt nach einem Fehler beim gemeldeten Offset fort.
- Solange ein Auftrag läuft oder ein Modul eingerichtet wird, fragt die Seite alle 2 Sekunden nach. Ungespeicherte Regeln bleiben dabei stehen. Der Hinweis „Lade die Seite gleich neu“ entfällt.

- [ ] Tests, zuerst rot: `Shows_what_a_package_wants_before_installing`, `Update_asks_only_for_new_rights`, `Remove_asks_and_data_needs_a_separate_tick`, `Shows_progress_and_the_reason_of_a_failure`, `Refresh_keeps_unsaved_rules`, `No_upload_button_when_it_is_off`,
      `Warns_when_the_server_cannot_protect`, `Leftovers_show_their_size`, `Roles_can_be_given_to_users_and_groups`. Texte aus dem Paket erscheinen als Text, auch `<script>` und Umkehrzeichen (`<bdi>`).
- [ ] Umsetzen. Im Browser ansehen: 1280 und 390 px, hell und dunkel, nur mit Tastatur, mit einem hochgeladenen Testpaket einmal ganz durch.
- [ ] Alle Tests grün. Commit: `feat: Module auf der Seite verwalten`.

## Aufgabe 8: Doku und Abnahme

**Dateien:** ändern `docs/authelia.md`, `docs/modul-vertrag.md`, `compose.example.yml`, `.github/module-testen.py`

- [ ] `docs/authelia.md`: `Modules__AllowUpload` (was man damit erlaubt), Module installieren und entfernen, `module.db` aus einer Sicherung zurückspielen: Container stoppen, `-wal`, `-shm` und `-journal` löschen, `.db` samt möglicher `-wal` kopieren, starten. Den Block einmal genau so ausführen.
- [ ] `docs/modul-vertrag.md`: Rollen gibt es jetzt. `migrate` bekommt auch ältere Stände, darf Dateien neben `module.db` nicht ändern oder löschen, nur neue anlegen. Paket bauen und hochladen. Bei „Schutz“ steht, dass Unraid-Kernel ihn womöglich nicht haben.
- [ ] `module-testen.py` um einen Durchlauf im echten Image erweitern, mit echten Prozessen: Paket hochladen, installieren, Notiz schreiben, auf eine höhere `dataVersion` aktualisieren, während der Migration `docker kill -s KILL`, wieder starten. Danach läuft die alte Version, und die Notiz ist da.
      Update wiederholen, die Notiz ist wieder da. Dafür schreibt das Testmodul bei vorhandener Datei `data/langsam` beim Migrieren eine Pause von 5 Sekunden.
- [ ] Ganze Suite in Release, `image-testen.sh`, `module-testen.py`, `startpaket-testen.py` grün.
- [ ] **Messen:** Leerlauf ohne Pakete gegen das Image von `main`, je acht Starts, kein erkennbarer Unterschied. Speicherspitze beim Installieren eines Pakets von 200 MB: Der Container bleibt unter 768 MB.
- [ ] **Update nachstellen:** Datenordner mit dem Image von `main`, dann das neue darauf. Alles wie vorher, Hochladen ist aus, `/data/modules` entsteht nicht.
- [ ] Commit: `docs: Module verwalten`. Pushen und PR gegen `main` öffnen. In der Beschreibung stehen die Abweichungen vom Entwurf, die Messwerte und was nicht geprüft wurde. Nicht mergen.

## Was danach noch fehlt

Von „Fertig, wenn“ deckt dieser PR die Punkte 4 und 6 ab, von Punkt 5 die neuen Admin-Routen und von Punkt 2 das abgelehnte hochgeladene Paket. Ein installiertes Modul hat noch keine Seite, nur API und Werkzeuge: Die kommt mit PR 4.
