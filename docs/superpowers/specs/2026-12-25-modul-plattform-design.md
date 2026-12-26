# Modul-Plattform, Teil 1: Vertrag, Versionen, Rechte, Verwaltung

Stand: 25.12.2026 · Status: freigegeben am 25.12.2026 · Grundlage: [Ergebnisse des Versuchs](2026-12-25-modulprozess-versuch.md)

## Ziel

Aus der Toolbox wird ein Werkzeugkasten: Ein Kern liefert, was jedes Werkzeug braucht (Anmeldung, Rechte, API, Rahmen der Webseite, Sicherung). Die
Werkzeuge kommen als Pakete dazu und lassen sich im Betrieb installieren, aktualisieren, abschalten und entfernen. So nimmt sich jeder, was er
braucht.

Dieser Teil baut das Fundament und zieht **Snippets** als erstes echtes Modul um. Danach steht der Vertrag, gegen den alle weiteren Module gebaut werden.

**Nicht dabei, mit eigenem Entwurf danach:** der Katalog auf GitHub, der Umzug von Bilder, Dateien und Dokumente, die Desktop-App als Hülle,
öffentliche Routen für Module, KI-Agenten am Eingang mit Login.

**Misslungen wäre es,**
- wenn jemand nach dem Update des Images etwas von Hand tun muss, um seine Snippets wiederzusehen, oder eines davon fehlt,
- wenn ein Modul die Sitzung eines Nutzers oder die Datenbank des Kerns lesen kann, obwohl die Verwaltung es als geschützt anzeigt,
- wenn ein misslungenes Update eines Moduls dessen Daten beschädigt oder andere Module mitreißt.

## Vom Nutzer entschieden

- Ein Admin installiert für alle, Rechte bestimmen, wer ein Modul benutzen darf.
- Module bringen Rollen als Teil des Vertrags mit, zentral verwaltet, auch über OIDC.
- Systemprogramme kommen mit dem Modul oder werden bei der Installation nachgeladen. Alles liegt in einem gemappten Ordner und übersteht einen Neustart.
- Module sind vom Kern getrennt. Versionen, Schemas und Kompatibilität sind von Anfang an geregelt.
- Der erste angemeldete Nutzer bekommt eine Einrichtungsseite.
- Die Seite eines Moduls spricht über ein eigenes JavaScript-SDK mit dem Rahmen, in beide Richtungen. Dazu gehören Fortschritt und Live-Daten, Unterseiten, externe Links, gemerkte Einstellungen, WebAssembly und Worker.
- Große Umbauten am Bestehenden sind in Ordnung.

Alles Weitere sind Vorschläge von mir und mit der Freigabe entschieden.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Trennung | eigener Prozess je Modul im selben Container, mit Landlock abgeschottet | DLL im Kern wie heute: keine Trennung, Installieren nur mit Neustart. Container je Modul: beste Trennung, bräuchte aber den Docker-Socket, also Rechte über den ganzen Server |
| Webseite der Module | eigene Seite im abgeschotteten iframe, dazu ein gemeinsamer Baukasten | Oberfläche als Beschreibung vom Backend: reicht für Formulare, nicht fürs Verpixeln. Blazor-Seiten im Kern: jedes Modul bräuchte einen neuen Kern |
| Daten | eigene SQLite-Datei je Modul | gemeinsame Datenbank mit Präfixen: nicht trennbar, nicht einzeln zu sichern oder zu löschen |
| Kompatibilität | Module nennen eine Version des **Vertrags** | Version des Kerns: Jedes Update des Kerns stellte alle Module in Frage |
| Ort der Pakete | unter `/data/modules`, das gibt es in jeder Installation | `/modules`: ist bisher nur lesend für eigene DLL-Module da, und Vorhandene müssten ihre `compose.yml` ändern |

## Begriffe und Ordner

```
/data/toolbox.db                      Kern: Nutzer, Tokens, Rechte, abgeschaltete Module
/data/modules/<id>/state.json         welche Version installiert ist, für das Modul nicht erreichbar
/data/modules/<id>/packages/<version>-<prüfsumme>/  Paket, für das Modul nur lesbar
/data/modules/<id>/data/              Daten des Moduls, darin module.db
/data/backups/<id>/                   Sicherungen von module.db
/tmp/toolbox/<id>/                    Socket und Zwischendateien, bei jedem Start leer
```

Die Prüfsumme im Namen (12 Zeichen) gilt dem Inhalt des Pakets. So liegen zwei Pakete derselben Version nebeneinander, und der Kern überschreibt nie den laufenden Ordner.

`Modules__Directory` verlegt `/data/modules`, etwa auf eine andere Platte. Der Ordner muss lokal liegen und Programme ausführen dürfen.

**Bisherige Module** (Bilder, Dateien, Dokumente und eigene DLL-Module aus `Modules__Paths`) laufen unverändert im Kern weiter, bis sie umgezogen sind. Rechte und
Abschalten gelten auch für sie, Installieren, Aktualisieren und Entfernen nicht. Eine ID gibt es nur einmal: Ein Paket mit der ID eines bisherigen Moduls wird abgelehnt.

## Das Paket

Eine ZIP-Datei mit `module.json` im Wurzelverzeichnis:

```json
{
  "contract": "1.0",
  "id": "snippets",
  "name": "Snippets",
  "description": "Textschnipsel ablegen und auf anderen Geräten holen",
  "version": "1.0.0",
  "run": "Toolbox.Snippets.dll",
  "page": "web/index.html",
  "dataVersion": 1,
  "cleanupHours": 24,
  "rights": [],
  "roles": [],
  "downloads": []
}
```

| Feld | Bedeutung |
|---|---|
| `contract` | kleinste Vertragsversion, die das Modul braucht. Der Kern liest dieses Feld zuerst |
| `id` | `a-z` und `0-9`, beginnt mit einem Buchstaben, höchstens 32 Zeichen. Die reservierten IDs von heute bleiben |
| `version` | drei Zahlen, `1.4.0`, ohne Zusätze |
| `arch` | freiwillig: `amd64` oder `arm64`, wenn das Paket nur dort läuft. Ohne Angabe läuft es überall. Dieselbe Version darf es je Architektur einmal geben |
| `run` | DLL für .NET 11. Fehlt es, hat das Modul keinen Prozess, keine API und keine Daten (später QR-Code und Passwörter) |
| `page` | Startdatei der Seite; alles daneben und darunter liefert der Kern aus. Fehlt es, hat das Modul keinen Eintrag in der Leiste |
| `dataVersion` | Stand der Daten, ganze Zahl ab 1. Fehlt es, speichert das Modul nichts, und es gibt weder `migrate` noch Sicherung |
| `cleanupHours` | Abstand der Aufräumaufrufe, 1 bis 168. Fehlt es, gibt es keine |
| `rights` | was über das Übliche hinausgeht. In 1.0 nur `network`: ausgehende Verbindungen |
| `roles` | höchstens 20, je `{"id": "editor", "name": "Bearbeiten", "description": "…"}` |
| `downloads` | je `{"name", "arch", "url", "sha256", "size"}` |

- **Streng gelesen:** Unbekannte Felder, Rechte und Werte lehnt der Kern ab. Er kennt jedes Feld bis zu seiner Vertragsversion, alles andere ist ein Fehler im Paket.
- **Programme** liegen unter `bin/`, nur dort setzt der Kern das Ausführen-Bit. `arch` ist `amd64` oder `arm64`; geladen wird nur das Passende. Fehlt zu einem Namen
  die Architektur des Servers, lehnt der Kern die Installation ab.
- **Nachladen:** nur https, auch nach Weiterleitungen, mit Größe und SHA-256 aus dem Manifest. `.zip` und `.tar.gz` landen entpackt in `bin/<name>/`, eine einzelne Datei als
  `bin/<name>/<name>`. Danach braucht das Modul kein Netz mehr dafür. Ein frei schreibbares Installationsskript gibt es nicht: Was geladen wird, soll der Admin vorher sehen.
- **Grenzen:** Paket 200 MB, alles entpackt 1 GB, 10.000 Dateien. Pfade nach außen und Verknüpfungen in Archiven lehnt der Kern ab.

## Der Vertrag zwischen Kern und Modul

Vertrag 1.0 besteht aus dem Manifest, dem Protokoll am Socket, dem JavaScript-SDK für die Webseite und der Laufzeit .NET 11 mit ASP.NET Core. Er steht in
`docs/modul-vertrag.md`, und der Kern nennt seine Version auf der Seite „Module“.

### Start

Der Kern startet `dotnet <run>` über den Schutzstarter. Mit übergeben werden nur diese Umgebungsvariablen, nie die Einstellungen des Kerns:

| Variable | Inhalt |
|---|---|
| `TOOLBOX_MODE` | `serve` oder `migrate` |
| `TOOLBOX_SOCKET` | Unix-Socket, an dem das Modul HTTP spricht |
| `TOOLBOX_SECRET` | bei jedem Start neu, 256 Bit |
| `TOOLBOX_DATA`, `TOOLBOX_TEMP` | die beiden beschreibbaren Ordner |

Dazu kommt, was .NET selbst braucht. Für jedes Modul gilt eine Obergrenze von 256 MB für den Heap.

- `serve`: Das Modul ist bereit, sobald `GET /_toolbox/info` antwortet. Darin stehen ID, Version und seine Werkzeuge für KI-Agenten mit Schema.
- `migrate`: Das Modul bringt seine Daten auf den neuen Stand und endet mit 0. Auch die erste Einrichtung läuft so. Danach gibt es `module.db`, und
  darin steht die `dataVersion` als `PRAGMA user_version`. Das erledigt das SDK für das Backend. So trägt auch jede Sicherung ihren Stand in sich.
- Endet die Standardeingabe, beendet sich das Modul. So bleibt nichts übrig, wenn der Kern abstürzt.

### Anfragen

`/api/<id>/…` reicht der Kern mit unverändertem Pfad weiter. Vorher prüft er Anmeldung, Herkunft und Zugriff wie heute.

| Kopfzeile | Inhalt |
|---|---|
| `Toolbox-Secret` | ohne sie antwortet das Modul mit 403 |
| `Toolbox-User`, `Toolbox-User-Name` | ID und Name, der Name in Prozentschreibweise |
| `Toolbox-Caller` | `session`, `token` oder `agent` |
| `Toolbox-Roles` | IDs der Rollen, mit Komma getrennt |

- **Hin** entfernt der Kern `Cookie`, `Authorization` und alles, was mit `Toolbox-` beginnt.
- **Zurück** entfernt er `Set-Cookie`, `Clear-Site-Data` und `Service-Worker-Allowed` und setzt `no-store`, `nosniff` und `Content-Security-Policy: sandbox; default-src 'none'; frame-ancestors 'none'`. Ohne
  das liefe eine HTML-Antwort eines Moduls, direkt im Browser geöffnet, mit der Sitzung des Nutzers.
- Body höchstens 30 MB. Kommt nach 90 Sekunden kein Anfang der Antwort, bricht der Kern mit 504 ab. WebSockets gibt es nicht.
- **Fortlaufende Antworten** reicht der Kern stückweise durch. Nach 10 Minuten beendet er sie, damit eine abgelaufene Sitzung oder entzogener Zugriff nicht unbegrenzt weiterliest; das Modul fragt dann neu an. Solange eine läuft, gilt das Modul nicht als
  untätig. Ein Update beendet sie nach den 30 Sekunden.
- Ablehnungen sind Problem Details wie heute.

### Weitere Aufrufe des Kerns

| Aufruf | Wofür |
|---|---|
| `POST /_toolbox/tools/<name>` | Werkzeug für KI-Agenten: Argumente als JSON hinein, Ergebnis oder Problem Details heraus |
| `POST /_toolbox/cleanup` | Aufräumen, ohne Nutzer, höchstens 10 Minuten |
| `GET /_toolbox/openapi.json` | Beschreibung der Routen für `/docs`, freiwillig |

Liste der Werkzeuge und API-Beschreibung holt der Kern einmal bei der Installation und hebt sie auf, damit sie kein schlafendes Modul weckt. Werkzeuge sind ab jetzt
freiwillig. Für ihre Namen gelten die Regeln von heute. `/docs` zeigt die Module als eigene Beschreibungen, nur die, die der Nutzer benutzen darf. Das kommt
mit PR 5: Dort laufen Skripte mit der Sitzung des Nutzers, die Texte eines Moduls brauchen also eine eigene Prüfung.

### SDK für das Backend

`Toolbox.Abstractions` bleibt die Schnittstelle für den Code. Ein neues Projekt `Toolbox.Module` übersetzt sie in das Protokoll: Es stellt `ICurrentUser` bereit (neu mit
`HasRole`), dazu Datenbank, Aufräumen, Werkzeuge und Ablehnungen. Das Modul bekommt ein `Main` mit einer Zeile, sein übriger Code bleibt. Es bleibt vorerst ein Projekt im
Repository, ein NuGet-Paket kommt mit dem Katalog.

## Versionen

**Vertrag, `Haupt.Neben`:**
- Neben steigt, wenn etwas dazukommt. Ein Modul für 1.2 läuft mit jedem Kern ab 1.2 und unter 2.0.
- Haupt steigt, wenn etwas wegfällt oder sich ändert, auch bei einer neuen .NET-Version, mit der ältere Module nicht laufen. Der Kern unterstützt dann den vorigen Hauptvertrag
  noch mindestens 6 Monate.
- Passt nach einem Update des Kerns ein installiertes Modul nicht mehr, bleibt es mit seinen Daten liegen, und die Verwaltung nennt den Grund.

**Modul:**
- Es geht nur aufwärts. Dieselbe Version mit anderem Inhalt lehnt der Kern beim Upload ab.
- **Ausnahme sind Pakete aus dem Image:** Das Image wird wöchentlich neu gebaut, um Sicherheitsupdates von .NET, EF Core und SQLite mitzunehmen. Ist ein Modul aus dem Image installiert und dort bei gleicher Version der Inhalt ein
  anderer, tauscht der Kern das Paket gleich nach dem Start im Hintergrund aus. Bis dahin antwortet das alte. Niemand muss dafür eine Nummer erhöhen. `dataVersion`, Rechte und Downloads müssen gleich sein, das prüft der Build.
- `dataVersion` steigt mit jeder Änderung an den Daten und sinkt nie. Ist sie im Paket kleiner als der Stand in `module.db`, wird es abgelehnt.
- Die vorige Version bleibt liegen. „Zurück auf 1.3.2“ geht, solange beide dieselbe `dataVersion` haben. Sonst bleibt die Sicherung, zurückgespielt nach Anleitung. Nach „Zurück“ kommt die
  übersprungene Version nicht von selbst wieder, auch nicht aus dem Image. Erst eine höhere spielt der Kern wieder von allein ein.

## Rechte

**Admin** ist, wer eines davon erfüllt:
- Er hat die Einrichtung abgeschlossen, siehe unten.
- `docker exec toolbox toolbox user admin <name>`; `user unadmin <name>` nimmt es zurück.
- Mitglied der OIDC-Gruppe aus `Auth__AdminGroup`.

Admin-Aktionen gehen nur mit Browser-Sitzung, nie mit Token
oder als Agent. Admin zu sein heißt verwalten: Ein Modul benutzen darf auch er nur mit Zugriff, den er sich geben kann.

### Einrichtung, `/setup`

```
Willkommen. Richte die Toolbox ein.

Du wirst Admin (berta). Admins verwalten Module und Rechte.

Wer darf was benutzen?
  Snippets     [x] an    (•) Alle   ( ) Auswählen …
  Bilder       [x] an    (•) Alle   ( ) Auswählen …
  …
Schutz der Module: Dateien ja · Netz ja · Signale nein

                              [Später]  [Einrichtung abschließen]
```

- **Wer sie sieht:** nur das älteste nicht gesperrte Konto, also wer sich als Erster angemeldet hat. Das gilt auch für vorhandene Installationen: Nach dem Update kommt nicht zufällig der Nächste dran, der die Seite öffnet. Ist `Auth__AdminGroup` gesetzt,
  sehen sie stattdessen die Mitglieder dieser Gruppe.
- **Wann:** beim Öffnen der Startseite, solange die Einrichtung nicht abgeschlossen ist. „Später“ gilt für diese Sitzung. Bis dahin läuft alles wie heute, für alle Nutzer. Es gibt nur noch keinen Admin.
- **Abschließen** macht zum Admin und speichert die Auswahl in einem Schritt. Danach gibt es `/setup` nicht mehr, auch wenn später kein Admin übrig ist. Dann hilft der Befehl, ebenso wenn das älteste Konto niemand mehr benutzt. Wer vorher per Befehl Admin
  wurde, sieht die Seite ebenfalls und das älteste Konto nicht mehr.
- Der Kern prüft bei jedem Aufruf selbst, wer darf. Es geht nur mit Browser-Sitzung, nie mit Token oder als Agent.
- **Grenze:** Bei einer neuen Installation wird Admin, wer sich zuerst anmeldet. Wer in Authelia mehrere Nutzer hat, meldet sich also gleich nach dem Start selbst an oder setzt `Auth__AdminGroup`. Das steht in beiden Anleitungen.
- Mit dem Katalog kommt hier die Auswahl der Module dazu, die man installieren möchte.

### Zugriff und Rollen

**Zugriff je Modul:** „Alle“ oder ausgewählte Gruppen und Nutzer. Voreingestellt ist „Alle“, das entspricht heute. Wer keinen Zugriff hat, sieht weder das Modul noch seine Werkzeuge und bekommt 403 an der
API. Tokens und Agenten können nie mehr als ihr Nutzer: Es zählt bei jeder Anfrage, was das Token nennt **und** der Nutzer darf.

**Rollen je Modul:** Das Modul erklärt sie, der Admin ordnet Gruppen und Nutzer zu, der Kern schickt sie mit. Durchsetzen muss sie das Modul. Fällt in einer neuen Version eine Rolle weg, verfällt
die Zuordnung. Neue Rollen hat zuerst niemand.

**Gruppen aus OIDC:** `Auth__Groups=true` fordert den Scope `groups` an. Voreingestellt ist aus, denn Authelia lehnt die Anmeldung sonst ab, solange der Scope dort nicht erlaubt ist.
`Auth__AdminGroup` ohne `Auth__Groups` verhindert den Start mit klarer Meldung. Ohne Gruppen lassen sich Nutzer einzeln eintragen, sobald sie sich einmal angemeldet haben. Das Startpaket
schaltet die Gruppen für neue Installationen ein, Admin wird man dort über die Einrichtung.

**Grenze:** Die Toolbox erfährt Gruppen nur bei der Anmeldung. Wer in Authelia eine Gruppe verliert, behält ihre Rechte in offenen Sitzungen bis zu 7 Tage und mit Tokens bis zur
nächsten Anmeldung. Sofort wirken Änderungen in der Toolbox selbst und `user disable`. Das steht in der Doku und auf der Seite.

## Verwaltung: Seite „Module“, `/module`

Nur für Admins, in der Leiste unten bei „Tokens“.

```
Module                                                    Vertrag 1.0
┌──────────────────────────────────────────────────────────────────┐
│ Snippets   1.0.0   aktiv                      Zugriff: Alle      │
│   Update 1.1.0 verfügbar   [Aktualisieren]                       │
│   [Rechte]  [Abschalten]  [Entfernen]                            │
├──────────────────────────────────────────────────────────────────┤
│ Bilder     im Kern   aktiv                    Zugriff: familie   │
│   [Rechte]  [Abschalten]                                         │
└──────────────────────────────────────────────────────────────────┘
Schutz: Dateien ja · Netz ja · Signale nein (Kernel zu alt)
[Paket hochladen]
```

Vor dem Installieren zeigt die Toolbox, was sie gelesen hat, und der Admin bestätigt:

```
Dokumente 1.4.0 installieren?
  Rechte      Verbindungen ins Netz
  Lädt nach   qpdf von github.com, 8 MB
  Rollen      Bearbeiten
  Zugriff     (•) Alle   ( ) Auswählen …
  Installiere nur, wem du vertraust. Der Schutz hilft gegen Fehler, nicht sicher gegen Böswillige.
                                             [Abbrechen] [Installieren]
```

- **Upload in Stücken** von 20 MB wie bei „Dateien“, denn der Proxy lässt nach Anleitung nur 32 MB durch.
- **Woher Pakete kommen:** aus dem Image (`/app/packages`) oder als Upload. Der Upload ist voreingestellt **aus** und wird mit `Modules__AllowUpload=true` erlaubt, denn wer eine Admin-Sitzung
  erbeutet, könnte sonst eigenen Code einspielen. Der Katalog wird später die dritte Quelle.
- **Pakete im Image:** Bringt ein neues Image eine neuere Version mit, spielt der Kern sie gleich nach dem Start im Hintergrund ein, außer sie will zusätzliche Rechte oder neue Downloads. Dann wartet sie auf den Admin.
- **Aktualisieren** fragt nur nach, wenn Rechte oder Downloads dazukommen.
- **Abschalten:** API und Werkzeuge geben 404, die Seite verschwindet, der Prozess endet, Aufräumen ruht. Daten, Rechte und Tokens bleiben.
- **Entfernen** löscht die Pakete. Daten, Sicherungen und Rechte bleiben, außer man setzt den Haken „Auch alle Daten löschen“. Auch `state.json` bleibt dann, mit dem Vermerk „entfernt“. Reste entfernter Module zeigt die Seite mit Größe und „Daten löschen“. Ein entferntes Modul
  aus dem Image kommt nicht von selbst wieder, sondern steht als „installierbar“ in der Liste.
- Jede Aktion steht mit Nutzer, Modul und Version im Log. Je Modul zeigt die Seite die letzten 50 Zeilen seiner Ausgabe, nur im Arbeitsspeicher gehalten.

### Ablauf eines Updates

1. Paket prüfen, in einen Nebenordner entpacken, nachladen, Prüfsummen vergleichen. Bis hier läuft die alte Version weiter.
2. Neue Anfragen warten, laufende dürfen noch 30 Sekunden zu Ende laufen, der Rest wird abgebrochen. Dann endet der Prozess.
3. `module.db` sichern, wenn `dataVersion` steigt. Danach `migrate`, höchstens 10 Minuten.
4. Neue Version starten, `/_toolbox/info` mit dem Manifest vergleichen, umschalten.
5. Geht ab Schritt 2 etwas schief: Sicherung zurück, alte Version weiter, der Grund steht auf der Seite.

Wartende Anfragen bekommen nach 30 Sekunden 503 mit `Retry-After`. Es läuft nur eine Installation zugleich. Bricht der Server mittendrin ab, erkennt der Kern das beim Start und stellt den Stand vor dem
Update her.

## Prozesse

- **Start bei Bedarf** beim ersten Aufruf, gleichzeitige Aufrufe teilen sich einen Start. Nach 20 Sekunden ohne Bereitschaft gilt er als gescheitert: 503.
- **Neue Module** richtet der Kern im Hintergrund ein, eines nach dem anderen, und startet selbst sofort. Die Routen sind gleich da, eine Anfrage wartet wie bei jedem Start bis zu 30 Sekunden, danach 503 mit `Retry-After`. Nie 200, das hielten Skripte und Agenten für das Ergebnis. Die Werkzeuge erscheinen, sobald das Modul sie genannt hat. Klappt es nicht, versucht es der Kern nach 1, 2, 4 … höchstens 60 Minuten wieder. Abgeschaltete Module richtet er erst nach dem Einschalten ein. Die Seite „Module“ zeigt „Wird eingerichtet“.
- **Ende** nach 10 Minuten ohne Anfrage und beim Beenden des Kerns. Erst freundlich, nach 10 Sekunden hart.
- **Absturz:** Der nächste Aufruf startet neu. Nach drei Fehlstarts in Folge ist das Modul „gestört“, dann versucht es der Kern höchstens einmal je Minute. `/health` meldet `Degraded`.
- **Speicher voll:** Der Starter setzt `oom_score_adj` hoch, damit der Kernel zuerst Module beendet und nicht den Kern.
- **Ausgabe** des Moduls geht mit seiner ID ins Log, Zeilen gekürzt auf 2.000 Zeichen und höchstens 100 je Minute.
- **Aufräumen:** nacheinander, startet ein schlafendes Modul und lässt es danach wieder enden.

### Schutz

Der Starter ist ein kleines statisches C-Programm im Image. Er setzt `no_new_privs` und Landlock und startet dann das Modul:

- Lesen und ausführen: .NET, Systembibliotheken, eigenes Paket. Lesen und schreiben, nicht ausführen: eigene Daten und eigener Zwischenordner. Alles andere ist gesperrt.
- TCP ist gesperrt, mit dem Recht `network` sind ausgehende Verbindungen frei.
- Signale an fremde Prozesse sind gesperrt.

Wie viel davon wirkt, hängt vom Kernel ab: Dateien ab 5.13, TCP ab 6.7, Signale ab 6.12. Außerdem muss Landlock im Kernel eingeschaltet sein, und Docker darf es nicht sperren. Der Kern verlässt sich deshalb nicht auf die Nummer, sondern
probiert es beim Start aus und zeigt das Ergebnis auf der Seite „Module“.

**Fehlt der Schutz der Dateien,** laufen nur Pakete aus dem Image, mit Warnung. Sie sind so vertrauenswürdig wie der Kern, und heute läuft derselbe Code ganz ohne Trennung. Alle anderen Pakete lehnt der Kern dann ab, außer
der Betreiber setzt `Modules__AllowUnprotected=true`. **Vor PR 2** ist auf dem Zielserver nachzusehen, ob Landlock da ist. Fehlt es, bleibt der Aufbau gleich, aber fremde Module brauchen dann diese Einstellung.

**Was bleibt, auch mit vollem Schutz:** UDP ist offen, damit ließen sich Daten hinausschicken. Alle Module laufen unter demselben Nutzer. Das Versprechen lautet deshalb „Installiere nur, wem du vertraust“.

Der Kern folgt in Datenordnern von Modulen keinen Verknüpfungen, weder beim Sichern noch beim Zurückspielen oder Löschen. Sonst könnte ein Modul ihm die eigene Datenbank unterschieben.

## Sicherung

- **Was gilt, steht beim Modul:** die Version in `state.json`, der Stand der Daten in `module.db`. `toolbox.db` kennt nur Rechte und ob ein Modul abgeschaltet ist. Wer eine ältere `toolbox.db` zurückspielt, ändert also weder Version noch Daten eines Moduls.
  Fehlen dort die Rechte zu einem installierten Modul, hat niemand Zugriff, bis ein Admin entscheidet.
- Wer eine ältere `module.db` zurückspielt, bekommt sie beim nächsten Start des Moduls gesichert und auf den Stand der installierten Version gebracht. `docs/authelia.md` beschreibt beides.
- Täglich und vor jeder Änderung der Daten sichert der Kern `module.db` nach `/data/backups/<id>/`, je sieben Stück, benannt wie heute. Er kopiert die Datei, während das Modul steht. Schlafende Module weckt das nicht. Läuft eines 25 Stunden durch, hält der Kern es für die Kopie kurz an, Anfragen warten solange. Hat sich seit der letzten Sicherung nichts geändert,
  entfällt die tägliche.
- Dateien neben `module.db` sichert der Kern nicht, wie heute bei „Dateien“. Beim Migrieren darf ein Modul sie deshalb nicht ändern oder löschen, sondern nur neue anlegen. Alte räumt es frühestens in der Version darauf weg.

## Webseite

- Jedes Modul bekommt die Adresse `/m/<id>`, eigene Unterseiten darunter und einen Eintrag in der Leiste. Neu laden, Lesezeichen und der Zurück-Knopf funktionieren auch auf Unterseiten. Snippets steht oben, dann die bisherigen Bereiche, dann weitere Module nach Namen.
- `/` öffnet den ersten Eintrag der Leiste, für heutige Nutzer also weiterhin Snippets. Ohne einen Eintrag steht dort, dass noch kein Modul da ist, für Admins mit Link. Das kommt mit PR 5, vorher hat jeder mindestens „Teilen“ und „Generatoren“.
- Der iframe hat `sandbox="allow-scripts allow-downloads allow-forms"` und `allow="clipboard-write"`, nie `allow-same-origin`. Er füllt den Platz neben der Leiste und scrollt selbst. Seine Dateien kommen unter `/m-files/<ticket>/…`, denn er schickt kein Cookie mit. Das Ticket gilt für einen Nutzer, ein Modul und eine
  Version, solange dessen Sitzung gilt, höchstens 8 Stunden. Darunter gibt es nur Dateien des Pakets und das SDK, keine Daten. Deshalb dürfen sie auch von einer Seite ohne Herkunft gelesen werden (`Access-Control-Allow-Origin: *`), das brauchen JavaScript-Module im
  iframe.
- Die Dateien bekommen eine CSP: `sandbox allow-scripts allow-downloads allow-forms`, sonst liefe die Seite mit der Sitzung des Nutzers, sobald jemand ihre Adresse in einem eigenen Tab öffnet. Dazu nur Eigenes laden (`'self'` und die Adresse der Toolbox ausgeschrieben, wegen eines Fehlers in älterem WebKit), WebAssembly (`'wasm-unsafe-eval'`) und Worker aus `blob:` erlaubt, `connect-src 'none'`, `form-action 'none'`, einbetten nur durch die Toolbox. Die CSP des Rahmens erlaubt `frame-src 'self'`, damit die Seite des Moduls sich nicht selbst zu einer fremden Adresse
  schicken kann.

### Das SDK für die Seite

Der Kern liefert es neben den Dateien des Moduls aus, unter `_toolbox/v1/sdk.js`, mit Typen für TypeScript. Der Ordnername `_toolbox` ist im Paket deshalb verboten. Es gibt eine Fassung je Hauptversion des Vertrags, so kommen
Fehlerbehebungen bei allen Modulen an. **Zum Vertrag gehören die Funktionen des SDK.** Die Nachrichten dahinter, über einen `MessageChannel`, sind Sache des Kerns und dürfen sich ändern.

| Modul ruft die Toolbox | Wirkung |
|---|---|
| `api.get`, `post`, `patch`, `put`, `delete` | Anfrage an die eigene API, Pfade ab `/api/<id>/`. Eigene Kopfzeilen nur `Content-Type` und `Accept` |
| `api.upload(path, file, {onProgress})` | dasselbe mit Fortschritt, höchstens 30 MB je Anfrage |
| `api.stream(path)` | fortlaufende Antwort, höchstens 4 zugleich je Seite |
| `navigate(path)` | Unterseite `/m/<id>/<path>` öffnen, ohne den iframe neu zu laden |
| `openLink(url)` | externe Adresse, nur `http` und `https`. Der Rahmen zeigt sie ganz und fragt, dann öffnet er einen neuen Tab, ohne Herkunft zu verraten |
| `storage.get`, `set`, `remove` | Einstellungen in diesem Browser, je Modul und Nutzer, zusammen 64 KB. Nicht für Vertrauliches und nicht dauerhaft zugesichert |
| `draft.get`, `set` | ein ungespeicherter Text, höchstens 1 MB. Er übersteht Seitenwechsel und eine neue Anmeldung wie heute |
| `file(path)` | Datei aus dem eigenen Paket als Bytes, etwa eine `.wasm` |
| `worker(path)` | Worker aus einem Skript des Pakets. Direkt geht das ohne eigene Herkunft nicht. Nur klassische Worker aus einer Datei, ohne `import`: Als Modul starten sie in Chrome nicht |
| `save(name, data)` | speichert eine Datei beim Nutzer. Ein Link mit `download` auf `blob:` geht im iframe in Safari nicht |
| `copy(text)`, `announce(text)` | Zwischenablage, Meldung für Vorleser |
| `user` | Name und Rollen, nur für die Anzeige |

| Toolbox ruft das Modul | Wofür |
|---|---|
| `on("navigate")` | Unterseite geöffnet, auch beim Start und mit dem Zurück-Knopf |
| `on("theme")` | hell oder dunkel und die Farben, auch beim Start |
| `actions.register(id, name, fn)` | das Modul bietet eigene Aktionen an, höchstens 10. Der Rahmen zeigt sie als Knöpfe über der Seite, solange sie offen ist. Tastenkürzel in der Desktop-App kommen mit deren Entwurf |

- **Das SDK ist Komfort, kein Schutz.** Es läuft im iframe, ein Modul kann es verändern oder umgehen. Der Rahmen prüft jede Nachricht: nur diese Funktionen, nur mit gültigen Werten, Pfade erst nach dem Auflösen, Texte nur als
  Text. Anmeldung und Zugriff prüft der Kern, Rollen das Backend des Moduls.
- Der Rahmen nimmt Nachrichten nur von dem Kanal an, den er selbst für diesen iframe geöffnet hat.
- Neue Funktionen kommen mit einer neuen Nebenversion. Eine Funktion, die der Rahmen nicht kennt, scheitert mit klarer Meldung.
- Ohne SDK geht es auch: Eine Seite, die nichts vom Rahmen braucht, muss es nicht laden.

**Kopieren** ist die heikelste Stelle: Safari erlaubt es nur direkt im Klick, der Text kommt aber erst danach vom Server. Der Baukasten versucht es zuerst im iframe selbst, wie heute mit einem Versprechen auf den Text, dann über den Rahmen. Klappt beides
nicht, zeigt er den geladenen Text mit einem zweiten Knopf „Kopieren“. Was Browser davon zulassen, steht im
[Versuch zu Modulseiten](2026-12-26-modulseiten-versuch.md).

Läuft die Sitzung ab, führt der Rahmen zur Anmeldung und zurück, das Modul muss dafür nichts tun.

**Baukasten:** Stile, wenige fertige Elemente (Knopf, Feld, Liste, Meldung, Rückfrage), nach dem Aussehen von heute. Er kommt als JavaScript-Module und CSS **ohne Build-Schritt**, das Projekt braucht also
kein Node. Anders als das SDK liegt er jedem Paket als eigene Kopie bei, damit ein neuer Kern keine Seite verändert. Benutzen muss ihn niemand.

## Snippets zieht um

Das Backend bleibt bis auf `Main`. Die Adressen unter `/api/snippets`, die Werkzeuge und das Verhalten bleiben gleich, damit Desktop-App, Tokens, Skripte und Agenten ohne Änderung weiterlaufen. Die Seite
entsteht mit dem Baukasten neu und kann danach alles, was sie heute kann.

**Beim ersten Start des neuen Images**, noch bevor der Kern Anfragen annimmt, installiert er Snippets aus dem Image, auch bei neuen Installationen, solange es keinen Katalog gibt. Gibt es Tabellen `snippets_…` in
`toolbox.db`, zieht er sie vorher um:

1. `toolbox.db` sichern. Danach eine zufällige Umzugsnummer in `toolbox.db` schreiben.
2. Die Tabellen samt Verlauf der Migrationen in eine neue Datei kopieren, Zeilen zählen, in `module.db` umbenennen.
3. `migrate` ausführen, dann `state.json` mit der Umzugsnummer schreiben. Ab hier ist Snippets installiert.
4. Die alten Tabellen löschen.

| Beim Start gefunden | Bedeutet | Der Kern |
|---|---|---|
| alte Tabellen, kein `state.json` | neu oder abgebrochen | beginnt mit dem Umzug von vorn; eine schon vorhandene `module.db` legt er zu den Sicherungen |
| alte Tabellen, `state.json` mit derselben Nummer | vor Schritt 4 abgebrochen | löscht nur die alten Tabellen |
| alte Tabellen, `state.json` mit anderer oder ohne Nummer | eine alte `toolbox.db` wurde zurückgespielt oder das alte Image lief zwischendurch | **entscheidet nicht selbst** |

Im letzten Fall können beide Stände Snippets enthalten, die dem anderen fehlen. Snippets bleibt aus, und die Verwaltung zeigt beide mit Anzahl und Datum des neuesten Eintrags. Der Admin wählt einen, den anderen legt der Kern zu den
Sicherungen.

- Scheitert der Umzug dauerhaft, bleiben die alten Tabellen unberührt, der Kern startet trotzdem, und Snippets steht als „gestört“ mit Grund in der Verwaltung.
- War Snippets durch `Modules__Enabled` ausgeschlossen, wird es abgeschaltet eingetragen, mit übernommenen Daten. Danach gilt die Einstellung nur noch für bisherige Module.
- **Zurück zum alten Image** geht nur mit der Sicherung aus Schritt 1, und dabei verschiebt man den Ordner `/data/modules/snippets`. Das steht in den Hinweisen zur Version.

Das Kopieren nach Präfix wird allgemein gebaut, die übrigen Module brauchen es auch.

## Fertig, wenn

1. Eine Installation von heute mit Snippets, Tokens und Desktop-App läuft nach dem Austausch des Images ohne Änderung an `compose.yml` weiter. Zahl und Inhalt der Snippets sind gleich, auch wenn der Umzug an jeder Stelle einmal hart
   abgebrochen wurde. Eine zurückgespielte ältere `toolbox.db` überschreibt keine Snippets.
2. Ein Testmodul probiert im Image auf Linux alles aus der Tabelle „Trennung mit Landlock“ und wird überall abgewiesen, wo der Kernel es kann. Ohne Landlock erscheint die Warnung, und ein hochgeladenes Paket wird abgelehnt.
3. Eine Testseite im iframe versucht Cookie, Rahmen, direkte API, fremde API über das SDK und mit gefälschten Nachrichten daran vorbei, Wegnavigieren und Laden von außen: alles gesperrt. Öffnet man ihre Adresse direkt in einem Tab, kommt sie ebenso wenig an Sitzung und API. Eine HTML-Antwort unter `/api/<id>/` führt kein Skript aus.
   Das Testmodul benutzt jede Funktion des SDK einmal, in Chrome und Safari: auch Fortschritt, fortlaufende Antwort, Unterseite mit Neuladen und Zurück, externer Link, Speicher, Aktion, Worker und WebAssembly.
4. Update mit neuer `dataVersion` unter Last, das keine 30 Sekunden dauert: Jede Anfrage wird beantwortet, keine mit einem Fehler. Dauert es länger, kommt 503 mit `Retry-After`. Eine absichtlich scheiternde Migration lässt alte Version und Daten unverändert.
5. Jede Admin-Route weist Nutzer ohne Recht und Tokens mit 403 ab. Agenten erreichen sie wie heute gar nicht. Entzogener Zugriff wirkt bei der nächsten Anfrage, auch für Tokens und Agenten.
   Die Einrichtung öffnet nur für das älteste Konto, auch bei direktem Aufruf der Route, und nach dem Abschließen für niemanden mehr. Zwei gleichzeitige Abschlüsse ergeben einen.
6. Abgelehnt werden: falsche Prüfsummen, Pfade nach außen, Verknüpfungen, unbekannte Felder und Rechte, zu neuer Vertrag, kleinere `dataVersion`, doppelte ID.
7. Snippets kann auf der neuen Seite alles wie vorher, geprüft bei 1280 und 390 px, nur mit Tastatur, in Chrome und Safari. Was die Tests für API, Werkzeuge und Client erwarten, bleibt
   gleich; nur ihr Aufbau ändert sich. Dafür lässt das SDK für das Backend ein Modul im Testprozess laufen, mit gestellter Uhr. Mindestens ein Durchlauf geht über den echten Prozess.
8. Leerlauf mit Kern und schlafendem Snippets braucht nicht mehr Speicher als heute (gemessen, arm64: 98 MB). Beide Architekturen sind im CI gebaut, amd64 ist einmal gestartet.
9. `docs/modul-schreiben.md`, `docs/authelia.md` und der Skill `/neues-modul` beschreiben den neuen Weg, `docs/modul-vertrag.md` ist neu.

## Umfang

Fünf PRs nacheinander, jeder für sich lauffähig:

| PR | Inhalt | Danach sichtbar |
|---|---|---|
| 1 | Einrichtung, Admin, Gruppen, Zugriff je Modul, Abschalten, Seite „Module“ | Einrichtungsseite, Rechte für die heutigen Module |
| 2 | Paket, Manifest, Protokoll, SDK für das Backend, Prozesse, Schutzstarter | noch nichts, geprüft mit Testmodul |
| 3 | Installieren, Aktualisieren, Zurück, Entfernen, Nachladen, Sicherung, Rollen | Verwaltung von Paketen |
| 4 | Rahmen, JavaScript-SDK, Baukasten | Seite des Testmoduls |
| 5 | Umzug von Snippets, Daten, Doku, Skill | Snippets als Modul |

**Bezug zu Paket D:** D0 (öffentlicher Port) bleibt richtig und kann vorher gemergt werden. D2 (Secret Drop) und D1 (Kurzlinks) sollten warten und gleich als Module entstehen. Dafür kommt mit Vertrag 1.1 das Recht `public` dazu, das der Admin
bestätigt. Es ist der erste Schritt nach diesem Teil.

## Dem Umsetzer überlassen

Browser-Tests laufen mit Playwright in Chromium und WebKit, nur in Tests und im CI. Offen bleiben: Aufteilung der Klassen, Tabellen im Kern, genaue Texte, Aufbau der Testmodule, Schnitt der Elemente im Baukasten und wie `/docs` mehrere Beschreibungen anzeigt.
