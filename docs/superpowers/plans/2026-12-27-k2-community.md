# K2 Community-Module: Bauplan

> **Für Agenten:** Mit superpowers:subagent-driven-development oder superpowers:executing-plans Aufgabe für Aufgabe umsetzen. Schritte sind abhakbar.

**Ziel:** Ein Admin trägt die Adresse eines fremden Git-Repositorys ein, sieht dessen Module und installiert und aktualisiert sie. Kein Modul kommt dabei unbemerkt an die Daten eines anderen.

**Aufbau:** Aus der einen Quelle von PR 1 werden mehrere: `CatalogSource` bleibt „eine Liste holen und merken“, `CatalogSources` verwaltet Katalog und Adressen. Neu ist die Herkunft (`PackageOrigin`): Sie steht in `state.json`, und eine einzige Stelle entscheidet, welche Herkunft welche ersetzen darf.

**Technik:** wie PR 1, keine neuen Pakete.

**Entwurf:** [Katalog und Community-Module](../specs/2026-12-27-katalog-design.md). Dieser Plan ist **PR 2**, nach dem Sprach-PR und vor PR 3.

**Voraussetzung:** [S1 Englisch und Deutsch](2026-12-27-s1-sprachen.md) ist gemergt.

**Branch:** `feat/community`, danach von `origin/main` abgezweigt.

## Grenzen

- **Sprache:** Jeder Text ist ein `Text` mit Englisch im Code und Deutsch in `de.json`. Angezeigt wird, was der Client bevorzugt. Dieser Plan nennt die deutschen Fassungen, per Du, die wichtigsten englischen stehen unten. Logs nur Englisch.
- Warnungen sind Fehler. Öffentliches Repository: in Beispielen `example.com` und „berta“.
- Höchstens 20 Adressen. Sonst gelten die Grenzen aus PR 1 je Quelle: Liste 1 MB und 20 Sekunden, Paket 200 MB und 10 Minuten, nur `https`, höchstens fünf Weiterleitungen.
- `Modules__AllowCommunity` ist voreingestellt `false`. Installiert wird nur, was ein Admin mit Browser-Sitzung bestätigt.
- Meldungen nennen nie den Inhalt einer Antwort. Anfragen nennen nur `User-Agent: Toolbox`.
- Alle Texte aus Quellen sind reiner Text in `bdi`. Die Adresse steht als Herkunft immer ganz da, auch bei 390 px.
- Ohne Internet läuft alles wie heute. Keine Seite, kein Start und kein `/health` wartet auf eine Quelle.
- Vertrag und `module.json` ändern sich nicht.
- **Nicht in diesem PR:** NuGet, Vorlage, Ablauf für fremde Repositories und die Anleitung für Autoren (PR 3).
- Nie mergen, kein Auto-Merge.

## Freizugeben: Abweichungen vom Entwurf

1. **Die offenen Kleinigkeiten aus PR 1 kommen mit** (Aufgabe 1). Sie liegen genau in den Dateien, die sich hier ändern.
2. **Die Übernahme fremder Daten bestätigt der Admin auch gegenüber dem Server**, nicht nur auf der Seite. Ändert sich zwischen Ansehen und Klick, wessen Daten daliegen, lehnt der Server ab.
3. **Bei `Modules__Catalog=false` schützt der Kern nur die IDs aus dem Image.** Eine Liste des Katalogs hat er dann nicht.

4. **Keine Quelle führt ins Heimnetz** (Nachtrag, freigegeben am 27.12.2026), siehe Aufgabe 2.

**Festgelegt, wo der Entwurf es offen lässt:**

- Die Adressen liegen in `/data/modules/.katalog/quellen.json`, je Adresse die letzte Liste daneben in `<sha256 der Adresse>.json`. Die des Katalogs bleibt `liste.json`. In die Sicherung kommen sie nicht: Installierte Module kennen ihre Adresse selbst.
- Der Pfad einer Adresse unterscheidet Groß- und Kleinschreibung, denn viele Git-Server tun es. `berta/Wetter` und `berta/wetter` sind zwei Quellen.
- Eigene Adresse in `Modules__Catalog`: zählt als Herkunft „Toolbox“, heißt auf der Seite aber „Katalog von example.com“.
- Alle Quellen fragt der Kern gleichzeitig ab. Nacheinander dauerten 21 langsame bis zu 7 Minuten, und Cloudflare bricht nach 100 Sekunden ab.
- Auf der Karte eines installierten Community-Moduls steht seine Adresse. Ist sie nicht mehr eingetragen oder Community aus, steht dabei „ohne Updates“.

## Wer wen ersetzen darf

`Toolbox` heißt Image oder Katalog. Entschieden wird nur in `ModuleInstaller.Check`. Anzeige, Zählung und `ImageUpdates` fragen dieselbe Funktion.

| Installiert ↓ / Paket → | Toolbox | Upload | Community, Adresse A |
|---|---|---|---|
| nichts, ID frei | ja | ja | ja |
| nichts, ID gehört der Toolbox | ja | ja | nein: „Die ID „snippets“ gehört zur Toolbox.“ |
| Toolbox | ja | ja | nein, wie oben oder „Schon aus einer anderen Quelle installiert“ |
| Upload | ja | ja | nein: „Schon aus einer anderen Quelle installiert“ |
| Community A | nein, auch nicht durch ein neues Image | ja | ja, **auch wenn die ID inzwischen der Toolbox gehört** |
| Community B | nein | ja | nein: „Schon aus einer anderen Quelle installiert“ |

Zu jedem „andere Quelle“ gehört der Satz „Entferne das Modul zuerst.“ Regeln für Version, Inhalt, Architektur und Datenstand gelten danach unverändert.

## Texte in beiden Sprachen

Englisch ist die erste Sprache. Für alles, woran jemand eine Entscheidung festmacht, gilt dieser Wortlaut:

| Englisch (im Code) | Deutsch (`de.json`) |
|---|---|
| Nobody from Toolbox has reviewed this code. Only install it if you trust the source. | Diesen Code hat niemand von der Toolbox geprüft. Installiere nur, wem du vertraust. |
| Already installed from another source. Remove the module first. | Schon aus einer anderen Quelle installiert. Entferne das Modul zuerst. |
| The ID “{0}” belongs to Toolbox. | Die ID „{0}“ gehört zur Toolbox. |
| Takes over the data of “{0}” from {1}. | Übernimmt die Daten von „{0}“ aus {1}. |
| If you don’t want that, cancel and delete it first under “Data of removed modules”. | Willst du das nicht, brich ab und lösche sie zuerst unter „Reste entfernter Module“. |
| Modules from there keep running but no longer get updates. | Module von dort laufen weiter, bekommen aber keine Updates mehr. |
| Modules from other repositories can be enabled by the operator with {0}. | Module aus fremden Repositories erlaubt der Betreiber mit {0}. |

Name und Beschreibung aus `toolbox.json` erscheinen in der Sprache des Clients, wenn der Autor sie mit `translations` mitbringt, sonst wie geschrieben.

## Worauf beim Prüfen achten

1. Zwei Adressen bieten dieselbe freie ID an, und ein Admin sieht sich die eine an, während ein anderer die zweite installiert: Es landet nie ein Paket unter der falschen Herkunft (Aufgaben 3 und 5).
2. Direkt nach dem Start, bevor die Pakete im Image gelesen sind, installiert jemand ein Community-Modul mit der ID `snippets`: abgelehnt (Aufgabe 3).
3. Ein Modul wurde vor diesem PR entfernt, `state.json` nennt keine Herkunft: Die Rückfrage sagt, dass Daten unbekannter Herkunft da sind (Aufgabe 3).
4. Eine Adresse wird entfernt, während ihre Liste oder ihr Paket lädt: Nichts davon taucht danach wieder auf, auch nicht auf der Platte (Aufgaben 4 und 5).
5. `quellen.json` ist beschädigt oder die Platte voll: Der Kern startet, der Katalog geht weiter, und eine unlesbare Datei wird nicht stillschweigend überschrieben (Aufgabe 4).
6. Eine Quelle aus dem Internet leitet auf eine Adresse im Heimnetz weiter, nennt dort ein Paket oder einen Download, oder ihr eigener Name zeigt nach dem Eintragen dorthin: Dort kommt keine Verbindung an, auch nicht über eine, die für eine andere Quelle schon offen ist (Aufgabe 2).
7. Verkleidete Adressen, etwa `https://github.com@example.com/x`, `https://gıthub.com/berta/x` oder `..` im Branch: abgelehnt oder so angezeigt, dass man es sieht (Aufgabe 2).

## Dateien

| Datei | Aufgabe |
|---|---|
| `src/Toolbox.Host/Packages/PackageOrigin.cs` neu | Herkunft und die Regel aus der Tabelle |
| `src/Toolbox.Host/Catalogs/RepositoryAddress.cs` neu | Adresse prüfen, vereinheitlichen, daraus die Adresse der Liste bilden |
| `src/Toolbox.Host/Packages/HomeNetwork.cs` neu | was zum Heimnetz zählt, und Verbindungen, die dort nie ankommen |
| `src/Toolbox.Host/Catalogs/CatalogSources.cs` neu | Katalog und eingetragene Adressen, hinzufügen und entfernen |
| `src/Toolbox.Host/Catalogs/ReservedIds.cs` neu | welche IDs der Toolbox gehören |
| `src/Toolbox.Host/Endpoints/SourceEndpoints.cs` neu | Routen für Quellen |
| `src/Toolbox.Host/Catalogs/*`, `Packages/PackageState.cs`, `ModuleInstaller.cs`, `ImageUpdates.cs`, `PackageViews.cs`, `InstalledModules.cs` | mehrere Quellen, Herkunft statt nur Art |
| `src/Toolbox.Web/Components/SourceList.razor` neu | Abschnitt „Quellen“, ersetzt `CatalogLine.razor` |
| `src/Toolbox.Web/Components/{CatalogRow,InstallDialog,ModuleCard}.razor`, `ModuleTexts.cs`, `Pages/Modules.razor` | Herkunft, Warnungen, Übernahme |
| `tests/Toolbox.Tests/FakeCatalog.cs` | kann mehrere Repositories unter `/<name>/raw/<branch>/toolbox.json` |

Testbefehl: `dotnet build && dotnet test --no-build --project tests/<Projekt> --filter-class "*<Klasse>" | grep -v '^{'`

---

## Aufgabe 1: Kleinigkeiten aus PR 1

**Dateien:** ändern `CatalogPackages.cs`, `CatalogViews.cs`, `PackageEndpoints.cs`, `CatalogRefresh.cs`, `CatalogRow.razor`, `CatalogLine.razor`, `ToolboxClient.cs`, `.github/katalog.py`; Tests in `CatalogInstallTests`, `CatalogSourceTests`, `CatalogPageTests`

- **Abbrechen trifft nur das eigene Paket:** `CatalogPackages.Drop(string id, CatalogVersion entry)` verwirft nur bei Übereinstimmung, sonst passiert nichts. `DELETE /api/modules/catalog/load?id=…&version=…`, beides Pflicht, sonst 400. `DropCatalogPackageAsync(id, version, ct)`.
- **`CatalogViews.Find` liest den Zustand einmal** und wählt aus genau dieser Liste.
- **Reparieren:** Ist das installierte Paket beschädigt und stammt aus dem Katalog, bietet der Kern es aus dem Katalog auch an, wenn das Image dieselbe Version hat.
- **`CatalogRefresh` schläft höchstens eine Stunde am Stück.** Sonst merkt es einen Fehler nach „Nach Updates suchen“ erst am nächsten Tag.
- Der Fehler einer gescheiterten Anfrage bekommt `role="alert"`. `CatalogRow` setzt den Fokus nur auf einen vorhandenen Knopf, sonst auf die Überschrift des Abschnitts.
- Die Beschreibung von `publish()` in `katalog.py` steht als Docstring vor der ersten Anweisung.

- [ ] Zuerst rot: `Cancelling_leaves_the_package_of_someone_else`, `List_that_changes_while_choosing_is_read_once` (Quelle wechselt zwischen zwei Listen, 200 Durchläufe, nie 500), `Damaged_catalog_module_is_offered_again_despite_the_image`, `Error_after_asking_by_hand_is_retried_within_the_hour`, `Failed_request_is_announced`, `Focus_has_a_place_when_the_button_is_gone`.
- [ ] Umsetzen, grün, `python3 .github/katalog-pruefen.py` läuft durch.
- [ ] Commit: `fix: Kleinigkeiten am Katalog`

## Aufgabe 2: Die Adresse und das Heimnetz

**Dateien:** neu `RepositoryAddress.cs`, `HomeNetwork.cs`, `RepositoryAddressTests.cs`, `HomeNetworkTests.cs`; ändern `HttpsDownload.cs`, `PackageDownloads.cs`

**Liefert:**
```csharp
/// <param name="Text">So steht sie überall: https://github.com/berta/toolbox-wetter oder mit #branch.</param>
public sealed record RepositoryAddress(string Text, Uri List)
{
    /// <exception cref="RejectedException">Mit dem Grund für den Admin.</exception>
    public static RepositoryAddress Parse(string? input);
}
```

- `List` ist `<adresse>/raw/<branch>/toolbox.json`, ohne Branch `HEAD`.
- Leerzeichen am Rand, `/` und `.git` am Ende fallen weg. Der Host wird klein und in Punycode geschrieben, Port 443 fällt weg, ein anderer bleibt.
- Der Pfad hat mindestens einen Teil, nur `A–Z a–z 0–9 . _ ~ - /`, keinen leeren Teil und keinen aus `.` oder `..`. Dasselbe gilt für den Branch. Zusammen höchstens 300 Zeichen. Geprüft wird die Eingabe, nicht was `Uri` daraus macht: Es löst `..` still auf.

| Eingabe | Ergebnis |
|---|---|
| `https://GitHub.com/berta/toolbox-wetter.git/` | `https://github.com/berta/toolbox-wetter` |
| `https://git.example.com:8443/a/b/c#dev/neu` | Liste `https://git.example.com:8443/a/b/c/raw/dev/neu/toolbox.json` |
| `https://gıthub.com/berta/x` | Text beginnt mit `https://xn--` |
| `git@github.com:berta/x.git`, `ssh://…` | „Trage die Adresse mit https ein, so wie sie im Browser steht.“ |
| `http://…` | „Die Adresse muss mit https:// beginnen.“ |
| `https://berta:geheim@…`, `…?x=1` | „Name, Passwort und „?“ gehören nicht in die Adresse.“, ohne die Eingabe zu wiederholen |
| leer, `https://github.com`, `…/a/../b`, `…#../x`, `…#`, 301 Zeichen | abgelehnt |

- [ ] Zuerst rot: `RepositoryAddressTests` mit jeder Zeile der Tabelle als `InlineData`, dazu `Normalized_address_stays_the_same_when_parsed_again`.
**Das Heimnetz**

```csharp
/// <summary>Wohin eine Anfrage und alles, wohin sie weitergeleitet wird, darf.</summary>
public sealed class NetworkReach
{
    public static NetworkReach Anywhere { get; }          // Upload und Image, wie bisher
    public static NetworkReach Internet { get; }
    public static NetworkReach InternetAnd(Uri own);      // dazu genau dieser Host mit diesem Port
}
```

- `FetchAsync`, `ReadAsync` und `PackageDownloads.AddAsync` bekommen eine `NetworkReach`. `PreparedPackage` trägt sie, damit auch die Downloads aus dem Manifest daran gebunden sind.
- Zum Heimnetz zählen: der Server selbst, private, link-lokale und geteilte Adressen (`100.64.0.0/10`, etwa Tailscale), alles andere, was nicht ins Internet gehört, dieselben in IPv6 verpackt (IPv4-mapped, NAT64, 6to4, Teredo) und Netze, in denen der Server selbst steht.
- Der Kern löst den Namen selbst auf und verbindet sich nur mit einer geprüften IP. Verbindungen mit und ohne Zugang zum Heimnetz liegen in getrennten Vorräten.
- **Beim Eintragen** fragt der Kern zuerst ohne Zugang zum Heimnetz. Liegt der eingetragene Server selbst dort, fragt er noch einmal mit `InternetAnd` und merkt sich `"home": true`. Zeigt eine Adresse aus dem Internet erst später dorthin, lehnt er ab.
- Eine Adresse im Heimnetz erreicht dort nur sich selbst: Ein eigenes Gitea spiegelt womöglich fremde Repositories.
- Der Katalog darf an seine eigene Adresse, denn die legt der Betreiber fest.
- **Grenze:** IPv6-Adressen von Geräten zu Hause, die im Internet gültig sind, erkennt der Kern nur, wenn er im selben Netz steht. Das kommt in die Doku.

- [ ] Zuerst rot, `HomeNetworkTests`: jede Art von Adresse als `InlineData`; `Redirect_into_the_home_network_is_refused`, `Name_that_points_home_is_refused`, `Own_server_at_home_is_reached`, `Own_server_does_not_open_the_rest_of_the_home_network`, `Open_connection_of_another_source_is_not_shared`, `Downloads_of_a_module_stay_out_of_the_home_network`. Immer zählt der Zielserver, dass keine Verbindung ankam.
- [ ] Umsetzen, grün. Commit: `feat: Adressen von Repositories prüfen, Heimnetz schützen`

## Aufgabe 3: Herkunft

**Dateien:** neu `PackageOrigin.cs`, `ReservedIds.cs`, `tests/Toolbox.Tests/PackageOriginTests.cs`; ändern `PackageState.cs`, `InstalledModules.cs`, `ModuleInstaller.cs`, `ImageUpdates.cs`, `PackageStore.cs`, `PackageViews.cs`, `PackageEndpoints.cs`; Tests in `ModuleInstallerTests`, `ImageUpdatesTests`, `InstallRecoveryTests`, `PackageStateTests`

**Liefert:**
```csharp
public enum PackageSource { Image, Upload, Catalog, Community }

/// <param name="Address">Nur bei Community, siehe RepositoryAddress.Text.</param>
public sealed record PackageOrigin(PackageSource Source, string? Address = null)
{
    public bool IsToolbox { get; }                    // Image oder Catalog
    public bool IsSameAs(PackageOrigin other);        // Image und Catalog sind dasselbe
    /// <summary>Die Tabelle oben, ohne die Frage nach geschützten IDs.</summary>
    public bool MayReplace(PackageOrigin installed);
}

// PackageState.cs: Address ist null außer bei Community
public sealed record InstalledVersion(string Version, PackageSource Source, string Content, string? Address = null);
public sealed record PackageState(…, PackageOrigin? RemovedFrom = null);

// PackageStore.cs
public sealed record PreparedPackage(string Folder, ModuleManifest Manifest, PackageOrigin Origin, string Content);
public Task<PreparedPackage> PrepareAsync(string zipFile, PackageOrigin origin, CancellationToken ct);

/// <summary>IDs aus der letzten Liste des Katalogs und aus den Paketen im Image.</summary>
public sealed class ReservedIds(PackageStore store, CatalogSource toolbox) { public bool Contains(string id); }

// PackageViews.cs und PackageEndpoints.cs
public sealed record TakenData(PackageOrigin? From);  // From null: unbekannt
PackagePreview(…, string? Address, TakenData? TakesOver, …)
InstallRequest(string? Content, ModuleRulesRequest? Rules, string? Address, TakenData? TakesOver)
UpdateRequest(string? Content, string? Address)
```

- `PackageState.Read` lehnt Community ohne gültige Adresse ab, ebenso eine Adresse bei anderer Art. Geprüft mit `RepositoryAddress.Parse`, das Ergebnis muss gleich bleiben.
- **`ReservedIds` liest die IDs im Image selbst** mit `store.ReadManifests()`, einmal je Laufzeit. `store.Image` ist direkt nach dem Start noch leer.
- **Entfernen merkt sich `RemovedFrom`:** die Herkunft von `Current`, sonst das alte `RemovedFrom`. Mit „Auch alle Daten löschen“ bleibt es leer.
- **`TakesOver`** ist gesetzt, wenn `HasLeftovers(id)` gilt und `RemovedFrom` fehlt oder eine andere Herkunft nennt. `Install` vergleicht den Wert der Anfrage unter dem Schloss von `Begin` mit dem aktuellen und lehnt sonst mit 409 ab: „Inzwischen liegen andere Daten da. Sieh dir das Paket noch einmal an.“ `FirstInstall` braucht das nicht: Es fasst nichts an, wo schon `state.json` liegt.
- Ein Paket findet der Server über Inhalt **und** Adresse. Derselbe Inhalt aus zwei Quellen bleibt so bei der bestätigten.
- `FindError` behandelt Community wie Upload: ohne Schutz der Dateien nur mit `Modules__AllowUnprotected=true`.
- `ImageUpdates.ComesByItself` und `PackageViews.FindNews` fragen zuerst `MayReplace`.

- [ ] Zuerst rot, `PackageOriginTests`: jede Zelle der Tabelle, einmal gegen `MayReplace`, einmal durch `ModuleInstaller.Install`/`Update`.
- [ ] Zuerst rot, übrige Klassen: `New_image_does_not_replace_a_community_module` (höhere Version, Daten und Prozess unverändert), `Community_module_keeps_its_updates_after_the_id_became_reserved`, `Id_in_the_image_is_reserved_before_the_packages_are_loaded`, `Id_in_the_last_list_is_reserved_without_a_connection`, `Data_of_another_origin_must_be_confirmed` (Toolbox, Adresse, Upload und unbekannt; ohne Bestätigung 409, mit Bestätigung sind die Daten da), `Same_origin_needs_no_confirmation`, `Deleted_data_leaves_nothing_to_confirm`, `Interrupted_install_over_old_data_still_names_their_origin`, `Going_back_after_an_upload_restores_the_origin`, `State_without_origin_from_PR_1_is_read`.
- [ ] Umsetzen, grün. Commit: `feat: Herkunft von Modulen unterscheiden`

## Aufgabe 4: Mehrere Quellen

**Dateien:** neu `CatalogSources.cs`, `tests/Toolbox.Tests/CatalogSourcesTests.cs`; ändern `CatalogSource.cs`, `CatalogRefresh.cs`, `ProcessSetup.cs`, `Program.cs`, `FakeCatalog.cs`

**Liefert:**
```csharp
/// <param name="origin">Community mit Adresse oder der Katalog.</param>
public sealed class CatalogSource(PackageOrigin origin, Uri list, string file, HttpsDownload http, TimeProvider time, ILogger<CatalogSource> logger);

public sealed class CatalogSources : IDisposable
{
    public bool AllowCommunity { get; }
    public CatalogSource? Toolbox { get; }                      // null: ausgeschaltet
    public IReadOnlyList<CatalogSource> Active { get; }         // Community nur, wenn erlaubt
    public IReadOnlyList<string> Addresses { get; }             // eingetragen, auch wenn Community aus ist
    public Text? Error { get; }                                 // quellen.json ist nicht lesbar
    public Task<CatalogSource> AddAsync(string? input, JobOwner by, CancellationToken ct);
    public void Remove(string address, JobOwner by);
    public Task RefreshAsync(CancellationToken ct);             // alle gleichzeitig
}
```

- **`AddAsync`:** prüft Schalter (403), Adresse (400), doppelt (409) und 20 Adressen (409), holt die Liste und speichert erst danach. Zwischen Prüfen und Speichern liegt das Netz, darum wird unter dem Schloss noch einmal auf doppelt und Anzahl geprüft. Ist sie nicht lesbar: 400 mit dem Grund, nichts bleibt liegen.
- **`quellen.json`** schreibt der Kern wie `state.json` erst daneben und benennt dann um: `{"sources":[{"address":"https://…","home":false}]}`. Ist sie beschädigt, bleibt sie liegen, `Error` nennt den Grund, Hinzufügen und Entfernen antworten mit 409. Ein einzelner falscher Eintrag fehlt nur und steht im Log.
- **`Remove`:** nimmt die Adresse heraus, beendet ihre Abfrage, löscht die gemerkte Liste und lässt ein ladendes Paket von dort fallen. Eine Abfrage, die noch läuft, schreibt danach nichts mehr. Unbekannte Adresse: 404. Entfernen geht auch, wenn Community aus ist.
- **Log** je Änderung: `Source {Address} added by {UserName} ({UserId})`, ebenso `removed`.
- `CatalogSources.Error` und die Fehler der Quellen sind `Text`: Sie entstehen im Hintergrund, die Sprache steht erst bei der Anfrage fest.
- `CatalogRefresh` fragt jede Quelle zu ihrer eigenen Zeit, mit den Regeln aus PR 1. Eine langsame hält die anderen nicht auf.
- Gemerkte Listen lädt der Kern erst beim ersten Zugriff.

- [ ] Zuerst rot: `Address_is_saved_only_after_it_answered`, `Refused_addresses` (403, 400, 409 doppelt auch in anderer Schreibweise, 409 bei der 21.), `Two_admins_adding_the_same_address_get_one`, `Sources_survive_a_restart_without_a_connection`, `Slow_source_does_not_hold_up_the_others` (eine hängt, Katalog nach 1 Sekunde neu), `Removed_source_leaves_nothing_behind` (auch mitten in Abfrage und Laden), `Damaged_file_is_kept_and_named`, `Address_is_not_added_when_it_cannot_be_saved` (500 mit Grund, alte Datei unverändert), `Switched_off_sources_are_not_asked`, `Every_change_is_logged_with_user`, `Requests_say_nothing_about_the_server`.
- [ ] Umsetzen, grün, dazu alle `Catalog*`-Klassen. Commit: `feat: Mehrere Quellen für Module`

## Aufgabe 5: Angebote und Routen

**Dateien:** neu `SourceEndpoints.cs`; ändern `CatalogPackages.cs`, `CatalogViews.cs`, `ModuleAdministration.cs`, `PackageEndpoints.cs`, `Toolbox.Client/Models.cs`, `ToolboxClient.cs`; Tests in `CatalogInstallTests`, `PackageEndpointsTests`, neu `CommunityInstallTests.cs`

**Liefert:**
```csharp
// Address überall: null heißt Katalog der Toolbox
CatalogView(bool AllowCommunity, IReadOnlyList<SourceView> Sources, IReadOnlyList<CatalogOffer> Offers, CatalogLoad? Load, string? Error)
SourceView(string? Address, bool Home, string Title, DateTimeOffset? FetchedAt, string? Error, IReadOnlyList<string> Problems, IReadOnlyList<string> Offers)  // Offers: Namen
CatalogOffer(string Id, string Name, string Description, string? Address, string? Version, long Size, string? Installed, string? Note)
CatalogLoad(string Id, string? Address, string Version, long Received, long Size, string? Error, PackagePreview? Package)
PackageView(…, string? Address, bool HasUpdates)          // installiertes Modul; false: Adresse fehlt oder Community ist aus
```

| Route | Antwort |
|---|---|
| `POST /api/modules/sources` `{"address"}` | 200 mit `SourceView` |
| `POST /api/modules/sources/remove` `{"address"}` | 204 |
| `POST /api/modules/catalog/refresh` | 204, fragt alle |
| `POST /api/modules/catalog/load` `{"id","version","address"}` | 202 |
| `DELETE /api/modules/catalog/load?id&version&address` | 204 |

- `ModuleOverview.Catalog` ist nie mehr `null`. Ist der Katalog aus, fehlt nur seine Zeile in `Sources`.
- **Ein Angebot ist eindeutig durch ID und Adresse.** Darf es das installierte nicht ersetzen oder ist die ID geschützt, kommt es ohne Version, mit dem Grund aus der Tabelle als `Note` und ohne `Installed`. So steht es unter „Weitere Module“ und zählt nicht als Update.
- Ein Community-Modul, das genau so schon installiert ist, taucht nicht noch einmal auf.
- `CountUpdates` zählt nur Angebote, die das installierte ersetzen dürfen. Es liest weiter nur aus dem Speicher.
- `Load` prüft beim Nehmen (`TryUse`), dass die Quelle noch eingetragen und Community noch erlaubt ist.
- Alle neuen Routen: Admin mit Browser-Sitzung, sonst 401 oder 403, auch für Tokens.

- [ ] Zuerst rot, `CommunityInstallTests` (ganzer Kern gegen `FakeCatalog` mit zwei Repositories): `Module_from_an_address_is_installed_and_updated` (Daten bleiben), `Same_free_id_from_two_addresses_stays_apart`, `Second_source_cannot_slip_in_an_update` (höhere Version, zählt nicht, 409), `Reserved_id_is_explained`, `Removed_address_keeps_the_module_running_without_updates`, `Adding_it_again_brings_the_updates_back`, `Package_from_a_removed_address_cannot_be_confirmed`, `Identical_content_keeps_the_confirmed_origin`.
- [ ] `PackageEndpointsTests.Routes` um die neuen Routen ergänzen: Nutzer ohne Recht und Tokens bekommen 403.
- [ ] Umsetzen, grün. Commit: `feat: Module aus Community-Adressen installieren`

## Aufgabe 6: Die Seite „Module“

**Dateien:** neu `SourceList.razor`; löschen `CatalogLine.razor`; ändern `CatalogRow.razor`, `InstallDialog.razor`, `ModuleCard.razor`, `ModuleTexts.cs`, `Modules.razor`, `app.css`, `FakeApi.cs`; Tests in `CatalogPageTests`, `InstallDialogTests`, neu `SourceListTests.cs`, `CatalogTests` (Browser)

```
Quellen                                          [Nach Updates suchen]
  Katalog der Toolbox                            zuletzt gefragt vor 3 Std.
  github.com/berta/toolbox-wetter                vor 3 Std.   [Entfernen]
  Adresse eines Git-Repositorys
  [https://github.com/…                ]         [Hinzufügen]
```

- **Zeile einer Quelle:** Adresse ohne `https://`, umbrechend statt abgeschnitten, bei `home` „im Heimnetz“, Zeit, darunter Fehler und fehlerhafte Einträge wie heute.
- **Hinzufügen:** Enter oder Knopf, solange gesperrt mit „Liest …“. Danach steht dort und wird angesagt: „Hinzugefügt. Dort gibt es: Wetter, Müllabfuhr.“, bei mehr als fünf „… und 7 weitere“, bei keinem „Dort gibt es noch keine Module.“; das Feld ist leer und behält den Fokus. Ein Fehler steht am Feld (`aria-describedby`, `role="alert"`), die Eingabe bleibt.
- **Entfernen:** mit Rückfrage „Module von dort laufen weiter, bekommen aber keine Updates mehr.“ Danach Fokus auf die Überschrift „Quellen“.
- **Community aus:** statt des Felds „Module aus fremden Repositories erlaubt der Betreiber mit `Modules__AllowCommunity=true`.“ Schon eingetragene Adressen stehen mit „wird nicht gefragt“ da und lassen sich entfernen.
- **Angebot:** Herkunft „Community · github.com/berta/toolbox-wetter“.
- **Rückfrage** bei Community, in dieser Reihenfolge: Herkunft mit ganzer Adresse, „Diesen Code hat niemand von der Toolbox geprüft. Installiere nur, wem du vertraust.“, die Warnung ohne Abschottung wie beim Upload.
- **Übernahme**, bei jeder Herkunft: „Übernimmt die Daten von „Wetter“ aus github.com/berta/toolbox-wetter.“, sonst „… aus der Toolbox“, „… aus einem hochgeladenen Paket“ oder „… aus unbekannter Quelle“. Darunter: „Willst du das nicht, brich ab und lösche sie zuerst unter „Reste entfernter Module“.“
- **Karte:** „aus github.com/berta/toolbox-wetter“, ohne `HasUpdates` „· ohne Updates“.

- [ ] Zuerst rot, bUnit: Quellen (hinzufügen, Fehler, entfernen, Fokus, aus, unlesbare Datei), zwei Angebote mit gleicher ID ohne gemeinsamen Dialog, jede Warnung und jeder Übernahmetext mit `InlineData`, `Confirming_sends_address_and_taken_data`, `Text_from_a_source_stays_text`, `Warnings_are_shown_in_the_language_of_the_client` (beide Sprachen, Wortlaut aus der Tabelle), Karte mit und ohne Updates.
- [ ] Browser (Chromium und WebKit, 1280 und 390 px, nur Tastatur): Adresse eintragen, ansehen, installieren, Modul öffnen, Adresse entfernen. Der Fokus geht nie verloren, eine Adresse mit 300 Zeichen erzeugt kein seitliches Scrollen, beides auf Englisch und Deutsch.
- [ ] Umsetzen, grün. Commit: `feat: Quellen auf der Seite „Module“`

## Aufgabe 7: Am echten Image, Doku

**Dateien:** ändern `.github/katalog-testen.py`, `docs/authelia.md`, `docs/oberflaeche.md`, `docs/modul-schreiben.md`, `docs/modul-vertrag.md`, `compose.example.yml`, `README.md`, `.claude/skills/neues-modul/SKILL.md`

- [ ] `katalog-testen.py`, zweiter Kern gleichzeitig zum ersten: Testmodul über eine Adresse installieren, auf 1.1.0 aktualisieren, Daten sind da; Adresse entfernen, Neustart, Modul läuft. `snippets` von derselben Adresse wird abgelehnt. Ohne `Modules__AllowCommunity` antwortet das Eintragen mit 403. Zusammen höchstens 2 Minuten.
- [ ] `authelia.md`: Schalter und warum er aus ist, was eine Quelle erfährt, Wechsel des Besitzers eines Repositorys, Rückweg: Ein Image von vor diesem PR zeigt Community-Module als gestört, ihre Daten bleiben. `oberflaeche.md`: Quellen, Herkunft, Übernahme. `modul-schreiben.md` und `modul-vertrag.md`: Format von `toolbox.json` und Aufbau der Adresse, von Hand geschrieben, Ablauf folgt mit PR 3.
- [ ] Von Hand am echten Image: Tastatur in Chrome, Safari im iPhone-Simulator, einmal ohne Netz.
- [ ] Rückweg wirklich starten: Image von `main` vor diesem PR auf Daten mit einem Community-Modul. Der Kern ist da, das Modul gestört, die Daten unverändert. Danach mit dem neuen Image läuft es wieder.
- [ ] Leerlauf und Start gegen `main` messen, je 24-mal abwechselnd, ohne Quellen und mit 20 gemerkten Listen. Ziel ohne Quellen: höchstens 1 MB mehr, Start gleich schnell.
- [ ] Ganze Suite in Release, alle Image-Skripte. Eine frische Durchsicht des ganzen Branches, Wichtiges beheben.
- [ ] Commit: `docs: Community-Module`. Pushen und PR gegen `main` öffnen, mit Abweichungen, Messwerten, Rückweg und dem, was nicht geprüft wurde. Nicht mergen.

## Was erst PR 3 zeigt

Punkt 2 aus „Fertig, wenn“, also ein echtes fremdes Repository auf GitHub und eines auf Codeberg oder GitLab, braucht Vorlage und Ablauf. Hier steht dafür der nachgestellte Server mit Weiterleitungen und ETag.
