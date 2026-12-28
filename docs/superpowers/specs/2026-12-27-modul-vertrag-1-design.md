# Vertrag 1.0 für Module

Stand: 27.12.2026 · Status: vom Nutzer freigegeben am 27.12.2026 · Geprüft gegen `origin/main` (`08bcc23`)
· Umsetzung: [Bauplan](../plans/2026-12-27-v1-vertrag.md) · Vorgeschichte: [Modul-Plattform](2026-12-25-modul-plattform-design.md),
[Ideensammlung](2026-12-27-werkzeuge-ideen.md)

Dieses Dokument reicht zum Bauen aus, ohne die Gespräche davor zu kennen. **Alles hier ist aus dem Code gelesen, nichts wurde
gebaut oder ausprobiert.** Was deshalb zuerst zu klären ist, steht unter [Zuerst ausprobieren](#zuerst-ausprobieren).

## Ziel

Bald sollen mehrere KI-Agenten gleichzeitig Module bauen. Dafür muss vorher feststehen, was der Kern einem Modul zusagt. Heute gibt
es zwei Sorten: Snippets läuft als Paket im eigenen Prozess nach Vertrag 1.1. Bilder, Dateien und Dokumente laufen im Kern, mit
dessen vollen Rechten, und können Dinge, die der Vertrag nicht kennt.

Danach gilt:

- Der Vertrag kann alles, was die vorhandenen Module brauchen, und heißt **1.0**.
- Bilder, Dateien, Dokumente und die Generatoren sind Pakete nach diesem Vertrag. Im Kern liegt kein eigenes Modul mehr.
- Jedes Modul hat dieselbe Form: **Oberfläche in JavaScript** über das SDK, **Funktionen in C#** unter `/api/<id>/…`. Module, die alles im
  Browser erledigen, brauchen kein C#.

**Misslungen wäre es,** wenn Module danach vom Kern oder voneinander mehr wissen müssen als heute, wenn Uploads beim Seitenwechsel
wieder abbrechen, oder wenn der Container unter Last öfter an den Speicher stößt als vorher.

## Entschieden (vom Nutzer)

| Thema | Entscheidung |
|---|---|
| Version | Zurück auf 1.0. Die Toolbox läuft nur beim Nutzer selbst, fremde Installationen gibt es nicht. Snippets erscheint mit höherer Modulversion neu, alte Katalogeinträge kommen weg |
| Reihenfolge | erst der Vertrag samt Umzug, dann die Module in ein eigenes Repository (entschieden am 27.12.2026), dann der Skill `neues-modul`, dann das parallele Bauen neuer Module |
| Oberflächen | JavaScript mit SDK und Baukasten. Keine neuen Blazor-Seiten. Langfristig auch der Kern ohne Blazor |
| Kern | schlank. Er übernimmt nur, was ein Modul nicht selbst kann oder nicht selbst dürfen soll. Module rufen weder einander noch den Kern auf |
| Desktop | Ein lokaler Modus wird eine eigene Umgebung mit eigenen Daten, ohne Abgleich mit einem Server. Auf Windows und Mac sind Module dort nicht abgeschottet, die App sagt das. Module nennen die Systeme, auf denen sie laufen |

Alles andere in diesem Dokument war ein Vorschlag und gilt seit der Freigabe als entschieden.

## Mit der Freigabe entschieden

1. **Abgelegte Dateien werden nicht übernommen.** Sie laufen ohnehin nach 7 Tagen ab, eine Übernahme bräuchte Code im Kern, den danach
   niemand mehr braucht. Vor dem Update herunterladen, was noch gebraucht wird. `/data/dateien` und die alten Tabellen bleiben unberührt
   liegen, ein altes Image findet sie wieder vor.
2. **Der eigene Speicherort für „Dateien“ entfällt**, also `Dateien__Directory` und ein eigener Mount auf `/data/dateien`. Die Dateien liegen im
   Datenordner des Moduls, `/data/modules/dateien/data/dateien`. Diesen Ordner einzeln einzubinden geht nicht: `FirstInstall` hält einen schon
   vorhandenen Modulordner für fremd und installiert nichts, und beim Löschen der Daten lässt sich ein eingebundener Ordner nicht verschieben.

## Nicht dabei

- **Benachrichtigungen.** Sie lassen sich später ergänzen, ohne 1.0 zu brechen: Das Modul gibt Meldungen in seiner Antwort mit, der Kern prüft
  ein Recht und stellt zu.
- **Lokaler Modus.** Hier kommen nur die Angaben im Manifest dazu, die er später braucht.
- **Zugangsschlüssel** als Einstellung, eine Oberfläche für Einstellungen, schwere MCP-Werkzeuge.
- **Der Weg für Module im Kern** (`src/Modules`, `/modules`, `IHeavyWork` im Host) bleibt technisch bestehen, auch die Tests dafür. Ihn
  zu entfernen ist ein eigener Schritt.
- **Kurzlinks und Secret Drop.** Der Vertrag macht sie möglich, gebaut werden sie danach.
- **Die Kernseiten** (Module, Tokens, Einrichtung, Rahmen) in JavaScript, siehe [Danach](#danach).

## Drei Orte

| Ort | Was dorthin gehört |
|---|---|
| **Kern** (Vertrag) | Sicherheitsgrenzen, was laufen muss, während das Modul schläft, und was es nur einmal geben kann. Dazu müssen zwei echte Module es brauchen |
| **Baukasten und SDK** (`Toolbox.Kit`, `Toolbox.Module`) | gemeinsamer Code. Wird beim Bauen in jedes Paket kopiert, zur Laufzeit hängt niemand davon ab |
| **Modul** | alles andere |

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Version | 1.0 ohne Ausnahme, siehe [Rückkehr zu 1.0](#rückkehr-zu-10) | 1.2 weiterzählen: gegen den Wunsch des Nutzers; installierte Pakete mit „1.1“ weiter annehmen: unnötig, noch ist nichts deployed |
| Schwere Aufgaben | Manifest nennt die Routen, der Kern lässt immer nur eine durch | Modul fragt den Kern: bräuchte einen Rückkanal; Sperre je Modul: zwei Module rechnen zugleich |
| Öffentliche Routen | Manifest nennt Methode und Weg, der Kern prüft und leitet weiter | alles unter `/<id>/` öffentlich: `link.example.com/links/x` ist kein Kurzlink; Modul öffnet selbst einen Port: Landlock verbietet es, zu Recht |
| Gesperrte Besitzer | der Kern schickt ihre IDs mit | Modul nennt den Besitzer in der Antwort: Eine Nachricht, die nur einmal lesbar ist, wäre dann schon verbraucht |
| Einstellungen | Umgebungsvariablen des Kerns, geprüft nach dem Manifest | Eingabe auf der Webseite: mehr Oberfläche, bisher braucht es ein Modul |
| Uploads beim Seitenwechsel | Seite meldet „beschäftigt“, ihr iframe bleibt versteckt offen | Uploads im Rahmen selbst: Der Kern müsste die Warteschlangen der Module kennen; Service Worker: gehen in einer Seite ohne Herkunft nicht |
| Große Downloads | der Browser lädt selbst, ausgelöst vom Rahmen | wie bisher als Blob: 1 GB im Speicher des Tabs |

## Was der Vertrag 1.0 zusagt

**Alles aus dem heutigen [Vertrag 1.1](../../modul-vertrag.md) gilt weiter**, samt `translations`, `language` und der Zusage zu `Accept-Language`.
Neu ist das Folgende.

### Manifest

```json
{
  "contract": "1.0",
  "id": "beispiel",
  "name": "Example",
  "description": "Shows every new field.",
  "version": "1.0.0",
  "run": "Toolbox.Beispiel.dll",
  "page": "web/index.html",
  "os": ["linux"],
  "serverOnly": true,
  "rights": ["public"],
  "heavy": ["POST /convert"],
  "settings": [
    { "id": "maxFileMegabytes", "type": "number", "min": 1, "max": 1048576, "default": 1024 }
  ],
  "public": [
    { "method": "GET", "path": "/s/{key}" },
    { "method": "POST", "path": "/hook/{key}", "maxBytes": 262144 }
  ]
}
```

| Feld | Regeln | Fehlt es |
|---|---|---|
| `os` | Liste aus `linux`, `windows`, `macos`, nicht leer, nichts doppelt | mit `run`: nur `linux`. Ohne `run`: überall |
| `serverOnly` | `true` oder `false`. Ergibt nur auf einem Server Sinn, der lokale Modus bietet es nicht an | `false` |
| `heavy` | höchstens 20 Einträge `<METHODE> <Weg>`. Methode `GET`, `POST`, `PUT`, `PATCH`, `DELETE`. Der Weg beginnt mit `/`, gilt ab `/api/<id>`, besteht aus `a-z`, `0-9`, `-` und `/`, keine Platzhalter, keine leeren Teile und kein `/` am Ende, denn so ein Eintrag träfe nie eine Anfrage. `/` allein ist `/api/<id>` selbst. Nur mit `run` | nichts ist schwer |
| `settings` | höchstens 20. `id`: `[a-z][a-zA-Z0-9]{0,31}`, nur einmal, Groß und Klein zählt dabei nicht. `type`: nur `number`, eine ganze Zahl. `min` ≤ `default` ≤ `max`, alle drei Pflicht und vom Betrag höchstens 2^53−1. Nur mit `run` | keine |
| `public` | höchstens 20, siehe [Öffentliche Routen](#öffentliche-routen). Genau dann vorhanden, und dann nicht leer, wenn `rights` `public` nennt. Nur mit `run` | nichts ist öffentlich |
| `rights` | jetzt `network` und `public`, jedes höchstens einmal | keine |
| `downloads[].os` | eines aus `linux`, `windows`, `macos`. Doppelt ist ein Eintrag bei gleichem `name`, `arch` und `os` | `linux` |

Der Server versteht sich immer als `linux`, auch wenn jemand ihn zum Entwickeln auf einem Mac startet. Nennt ein Paket mit `run` kein `linux`, lehnt er es mit
Grund ab. Von den Downloads zählen nur die für `linux`. `serverOnly` liest und zeigt er nicht, er prüft nur die Form. Programme
unter `bin/` je System zu ordnen ist Sache des Moduls.

Der Build in `src/Packages` packt weiterhin nur Bibliotheken für Linux. Bis der lokale Modus kommt, nennt kein eigenes Modul mit `run` ein anderes System.

### Schwere Aufgaben

Eine Bildumwandlung braucht im größten Fall über 800 MB, also rechnet **über alle Module nur eine zugleich**.

- Passt eine Anfrage auf einen Eintrag in `heavy`, holt sich der Kern den Platz, **bevor** er das Modul weckt oder etwas an es schickt. Verglichen wird der
  aufgelöste Pfad ohne Schrägstrich am Ende, Groß und Klein zählt nicht. Sonst ließe sich die Sperre mit `/Convert/` umgehen, denn
  das Modul nimmt auch das an.
- Wartezeit höchstens 30 Sekunden, danach 503 mit `Retry-After` und dem Text wie heute („Toolbox is busy right now. Try again in a moment.“).
- Vom Eintreffen der Anfrage bis zum Anfang der Antwort vergehen höchstens 90 Sekunden, **Warten und Hochladen eingeschlossen**. Danach darf jedes weitere Stück
  der Antwort 90 Sekunden auf sich warten lassen. Beides ist wie bisher in `HeavyWork.cs`; die großzügigere Regel für normale Anfragen gilt hier
  nicht, sonst blockiert ein langsamer Upload alle.
- Auch wer das Ergebnis abholt, hat eine Frist: 30 Sekunden je Stück (höchstens 80 KB) und 3 Minuten für das ganze Verschicken. Zeit, in der noch gerechnet wird, zählt dabei nicht. Danach bricht der Kern die Verbindung ab. Das ist
  neu gegenüber `HeavyWork.cs`, dort lief beim Verschicken keine Frist: Verließ ein Handy mitten im Download das WLAN, bekamen alle anderen 503, solange seine Verbindung offen blieb. 3 Minuten, weil 25 MB über
  2 Mbit/s etwa 100 Sekunden dauern; so geht es auch bei schwankender oder nur gut halb so schneller Verbindung noch durch.
- Frei wird der Platz mit dem Ende der Antwort. Das Modul beendet sie erst, wenn sein Rechenprozess weg ist. Bricht der Nutzer ab, gibt ihn der Kern 2
  Sekunden später frei, denn vom Ende des Rechenprozesses erfährt er dann nichts.
- Der Kern schickt `Toolbox-Heavy: <Sekunden>` mit: so lange wartet er noch auf den Anfang der Antwort.
- Module im Kern und Pakete teilen sich **denselben** Platz.

**SDK für C#:** `IHeavyWork` und `HeavyJob` aus `Toolbox.Abstractions` gelten unverändert auch im Paket. Der Code der drei Module ändert sich
dafür nicht. Die Fassung in `Toolbox.Module` startet denselben Rechenprozess (`Toolbox.Worker`), hat aber keine eigene Sperre. Fehlt `Toolbox-Heavy`,
wirft sie `InvalidOperationException`: `The route "POST /convert" is missing under "heavy" in module.json.` So fällt ein vergessener Eintrag beim ersten Test auf. Ihre
Frist ist der Wert aus `Toolbox-Heavy` minus 2 Sekunden. Dann bekommt der Nutzer den Text des Moduls und nicht den des Kerns.

### Speicher und Warten

Ergänzt am 27.12.2026 auf Wunsch des Nutzers: Arbeiten mehrere Nutzer zugleich, darf kein Modul sterben, weil ein anderes rechnet.

- **Der Speicher des Containers ist einstellbar:** `mem_limit: ${TOOLBOX_MEMORY:-1536m}` in `compose.example.yml` und `startpaket/compose.yml`. Die Messungen unten
  stützen die Vorgabe. Eine Obergrenze bleibt, damit ein Fehler nicht den ganzen Host trifft.
- **Der Kern richtet sich nach dem vorhandenen Speicher:** Er liest beim Start die Grenze des Containers, ohne Grenze den Speicher des Hosts. Ist er knapp, beendet er vor einer schweren Aufgabe die Module, die gerade
  nichts tun. Reicht er, bleiben alle wach. Die Schwelle ist 1536 MiB: Ab da ist das Schlafenlegen nach den Messungen unnötig. Lässt sich der Speicher nicht ermitteln, gilt er als knapp.
- **Ein Modul mit laufender Anfrage beendet der Kern dafür nie.** Trifft eine Anfrage genau beim Schlafenlegen ein, kommt sie trotzdem durch.
- **Auf das Ende der anderen wartet der Kern höchstens 15 Sekunden,** gezählt ab dem Beginn des Beendens: Eines, das nie endet, hält also nur die erste Aufgabe auf. Nach 10 Sekunden beendet er sie hart. Lebt dann noch eines, steht eine Warnung im Log, und die Aufgabe beginnt trotzdem.
- **Zwischendateien einer Aufgabe** (`toolbox-aufgabe-*` in `TOOLBOX_TEMP`) löscht der Kern, sobald der Prozess des Moduls weg ist, nicht erst bei seinem nächsten Start. Sie zählen als Arbeitsspeicher.
- **Eine gemeinsame Warteschlange im Kern,** keine je Modul: Sonst rechneten zwei Module zugleich. Es bleibt bei einer schweren Aufgabe über alle Module, auch mit viel Speicher.
- **Die Seiten warten sichtbar:** Bei 503 mit `Retry-After` zeigen „Bilder“ und „Dokumente“, dass gerade eine andere Aufgabe läuft, und versuchen es von selbst weiter, bis sie dran sind oder der Nutzer abbricht. Jede Seite
  schickt nur eine Aufgabe zugleich.
- **Gemessen** in Paket B, Spitze in MB, ohne Auslagern auf die Platte. Das größte Bild hat 50 Megapixel, ist durchsichtig und wird WebP. „Andere“ sind JPEG mit 30 MB und CMYK nach WebP und HEIC nach PNG:

  | Grenze | Lage | größtes Bild | andere |
  |---|---|---|---|
  | 1536m | fünf Module arbeiten, eine Datei lädt hoch | geht, 1425 | gehen, 987 |
  | 1024m | ebenso | scheitert | gehen, 979 |
  | 1024m | die anderen schlafen, nichts lädt hoch | scheitert | gehen, 698 |
  | 768m | fünf Module arbeiten, eine Datei lädt hoch | scheitert | scheitern |
  | 768m | die anderen schlafen, nichts lädt hoch | scheitert | gehen, 690 |
  | 768m, `origin/main` | Snippets arbeitet, eine Datei lädt hoch | scheitert | gehen, 769 |

  Bilder und Dokumente liefen als Wegwerfpakete aus dem bisherigen Code, für „Dateien“ stand das Testpaket.
- **Wer stirbt, wenn der Speicher doch ausgeht:** Der Rechenprozess eines Pakets erbt `oom_score_adj` 500 vom Modul und kann ihn nicht auf 1000 setzen, denn Landlock sperrt das Schreiben in `/proc`. Er ist also nicht mehr bevorzugt an der Reihe, und es
  trifft manchmal auch ein unbeteiligtes Modul, aber vor dem Kern (0). Bei schweren Aufgaben im Kern gilt weiter 1000.
- **Nicht dabei:** gespeicherte Aufträge, deren Ergebnis man später abholt, und mehrere schwere Aufgaben zugleich. Beides lässt sich ergänzen, ohne 1.0 zu brechen.

### Einstellungen des Betreibers

- Der Betreiber setzt `Modules__Settings__<id>__<einstellung>`, etwa `Modules__Settings__dateien__maxFileMegabytes: "2048"`. **Nie** liest der Kern dafür einen
  Abschnitt, der nur wie das Modul heißt: Ein Modul namens `auth` könnte sich sonst `Auth:ClientSecret` geben lassen.
- Der Kern prüft den Wert nach dem Manifest. Passt er nicht, läuft das Modul nicht, und der Grund steht auf der Seite „Module“ und im Log: `The setting
  "Modules:Settings:dateien:days" must be a whole number from 1 to 3650, not "abc".`
- Einträge für unbekannte Einstellungen eines installierten Moduls stehen als Warnung im Log.
- Das Modul bekommt **alle** seine Einstellungen mit dem geltenden Wert in `TOOLBOX_SETTINGS`, als JSON: `{"maxFileMegabytes":2048,"days":7}`. Ohne Einstellungen
  fehlt die Variable.
- SDK: `config` in `ConfigureServices` enthält sie, `config["maxFileMegabytes"]` ist `"2048"`. Sonst bleibt `config` leer. Neu ist
  `ModulePaths(string Data, string Temp)` als Dienst, damit ein Modul seinen Datenordner kennt, ohne die Umgebung zu lesen.

### Öffentliche Routen

Für Einträge, die ein Nutzer ausdrücklich ohne Anmeldung erreichbar macht. Es gibt sie nur am Port für `Share__Url`; der
bestehende Aufbau in `PublicSite.cs` bleibt: eigene Kette, eigene Routentabelle, 60 Anfragen je Absender und Minute, keine Cookies und Tokens.

**Wege:** `method` ist `GET` oder `POST`. `path` hat 1 bis 5 Teile, jeder entweder fest (`a-z`, `0-9`, `-`, `.`, nicht nur Punkte) oder ganz ein
Platzhalter (`{name}`, Name aus `a-z`). `maxBytes` nur bei `POST`, 1 bis 1.000.000, Vorgabe 4.096. Kein Name eines Platzhalters steht zweimal im selben Weg. Zwei Wege, die sich nur im Namen des Platzhalters
oder in der Methode unterscheiden, sind bei verschiedenen Modulen derselbe Weg. Das zweite Modul lehnt der Kern beim Installieren mit Grund ab. Feste Teile gehen vor
Platzhalter: `/s` und `/{name}` dürfen verschiedenen Modulen gehören.

**Anfrage an das Modul:** Der Kern leitet `/s/abc?x=1` an `/public/s/abc?x=1` weiter.

- Im Pfad erlaubt sind nur `A-Z a-z 0-9 . _ ~ - /`, keine leeren Teile und weder `.` noch `..` als Teil. Alles andere ist 404, geprüft an der
  **rohen** Adresse. Die Abfrage geht unverändert mit.
- Kopfzeilen: `Toolbox-Secret`, `Toolbox-Caller: public` und `Toolbox-Blocked-Users`, die IDs aller gesperrten Nutzer mit Komma. Das Modul nimmt Kopfzeilen bis 256 KB an, genug für 5.000 Gesperrte. Kein `Toolbox-User`, keine Rollen.
- Das Modul nimmt unter `/public/` nur `Toolbox-Caller: public` an und `public` nur dort, sonst 403.
- Der Kern liest den Body vor dem Weiterleiten ganz und prüft dabei `maxBytes`. Er muss in 30 Sekunden da sein, sonst 408, und die Verbindung wird geschlossen. Alle Bodys zusammen belegen höchstens 16 MB (16 der größten),
  ein Absender allein höchstens ein Viertel davon (3 der größten), darüber sofort 503 mit `Retry-After`. Absender ist dasselbe wie bei den 60 Anfragen je Minute. Gezählt wird, was ankam, bis das Modul alles hat. Sonst legten Fremde den Port mit gehaltenen Bodys lahm. Anfragen ohne Body betrifft das nicht.
- Das Modul hat 30 Sekunden bis zum Anfang der Antwort.

**Antwort:** Es gilt dieselbe Liste erlaubter Kopfzeilen wie bei der API. `no-store`, `noindex` und CSP setzt weiterhin der Kern. 404 und 405 ergeben immer dieselbe Seite. Startet
das Modul nicht, stürzt es ab oder antwortet zu spät, sieht der Besucher eine schlichte Seite mit 503, **ohne** Name oder Meldung des Moduls. Ist das Modul
abgeschaltet oder entfernt, ist es 404.

**Öffentlich machen** darf nur eine Browser-Sitzung. Beim Start bekommt ein Modul mit dem Recht `public` die Adresse in `TOOLBOX_PUBLIC_URL`; ohne
`Share__Url` fehlt sie. Im SDK bleiben `IPublicModule` und `IPublicAccess` wie im Kern, mit denselben Status: `RequireAllowed()` ergibt 403 ohne Sitzung und 409 ohne Adresse,
`IsActiveAsync(userId)` ist `false` für Gesperrte. Neu ist `string? Address` an `IPublicAccess`, um fertige Links zu zeigen. Das SDK prüft beides im
Modul. Ein bösartiges Modul mit dem Recht `public` könnte es weglassen, deshalb bestätigt ein Admin das Recht beim Installieren und
sieht dort die Wege, bei `POST` mit der Grenze. Ein höheres `maxBytes` zählt bei einem Update wie ein neuer Weg.

### SDK für Seiten

Alles kommt zu `_toolbox/v1/sdk.js` dazu, `PROTOCOL` bleibt 1.

| Funktion | Verhalten |
|---|---|
| `download(pfad, name?)` | Der Browser lädt eine Datei der eigenen API herunter, ohne sie in den Speicher zu holen, auch 1 GB. Der Rahmen fragt vorher `/api/me`: Ist die Sitzung zu Ende, führt er zur Anmeldung; ist jemand anderes angemeldet, kommt 409. Das Versprechen erfüllt sich, sobald der Download **beginnt**. Was danach schiefgeht, zeigt nur der Browser |
| `api.upload(pfad, datei, { method })` | `method` ist `POST` (Vorgabe) oder `PUT`. „Dateien“ lädt Teile mit `PUT` hoch und braucht dabei den Fortschritt |
| `busy()` | Meldet die Seite als beschäftigt. Zurück kommt eine Funktion, die das beendet; zweimal aufgerufen schadet sie nicht. Mehrere Aufrufe zählen einzeln |

**Beschäftigte Seiten:**

- Wechselt der Nutzer innerhalb der Toolbox auf eine andere Seite, bleibt eine beschäftigte Seite samt ihren Anfragen unsichtbar offen. Kommt er zurück, sieht er dieselbe Seite, ohne
  neu zu laden, und sie bekommt `navigate` mit der aktuellen Unterseite.
- Sobald sie nicht mehr beschäftigt ist, wird eine unsichtbare Seite geschlossen. Nicht beschäftigte schließen sofort, wie bisher.
- Unsichtbar darf sie `navigate`, `openLink`, `copy` und `download` nicht: Fehler 409. `announce` und Aktionen haben dann keine Wirkung. `save` geht.
- Unsichtbar bekommt sie keine Tastatur. `hidden` und `inert` am Rahmen verhindern das nicht: Eine Seite, in die der Nutzer einmal geklickt hat, kann sich den Fokus holen und mitlesen,
  was er woanders tippt. Der Rahmen sieht deshalb alle 10 ms nach. Greift eine zu, schließt er sie, gibt die Tastatur zurück und meldet es sichtbar. Ganz ausschließen lässt es sich im
  Browser nicht: Eine Taste genau zwischen Griff und Nachsehen kann noch ankommen.
- Lädt sie sich neu oder wechselt das Dokument, ist sie nicht mehr beschäftigt.
- Abmelden schließt sie sofort. Benutzerwechsel in einem anderen Tab und ein abgeschaltetes Modul schließen sie, sobald die Toolbox es erfährt, spätestens wenn der Tab wieder zu
  sehen ist. Anfragen für den falschen Nutzer lehnt der Kern schon vorher ab, mit 409.
- Höchstens drei Seiten arbeiten unsichtbar. Bei der vierten schließt die, die am längsten unsichtbar ist, mit einer sichtbaren Meldung, die stehen bleibt. Die Seite, zu der der
  Nutzer gerade zurückkommt, zählt nicht mit.
- Solange eine Seite beschäftigt ist, fragt der Browser vor dem Schließen des Tabs nach.

### Baukasten

Gehört nicht zum Vertrag, wird aber von allen Umzügen gebraucht: `tabs`, `dropZone`, `progress`. Die genauen Funktionen stehen im
[Bauplan, Paket F](../plans/2026-12-27-v1-vertrag.md#paket-f-baukasten).

## Rückkehr zu 1.0

`ContractVersion.Current` wird 1.0, ohne Ausnahme: `"1.1"` lehnt der Kern überall ab, auch bei installierten Paketen. Noch ist nichts deployed, deshalb braucht es keinen
Übergang (Entscheidung des Nutzers vom 27.12.2026).

- Snippets erscheint als 1.2.0 mit Vertrag 1.0, `dataVersion` bleibt 1.
- `translations` setzt keinen Vertrag 1.1 mehr voraus.
- Im Katalog verschwinden die Einträge Snippets 1.0.0 und 1.1.0 **nach** dem Erscheinen von 1.2.0. Der Katalog ist der öffentliche Branch `katalog`; das macht der
  Nutzer oder jemand mit seinem ausdrücklichen Ja. Die Releases bleiben.

## Umzug der Module

Für alle vier gilt:

- **ID, Routen, Antworten, Fehlertexte und MCP-Werkzeuge bleiben gleich.** Tokens und Skripte laufen weiter. Neu ist nur, was unter [QR-Codes](#qr-codes) steht. Die vorhandenen Backend-Tests behalten ihre Erwartungen.
- `version` ist `1.0.0`, `contract` `1.0`. Keine Rechte, keine Downloads: So installiert die Toolbox sie beim Start von selbst. Wer sie benutzen darf, bleibt, wie der Admin es
  eingestellt hat.
- Die Adresse der Seite wird `/m/<id>/…` mit denselben Unterseiten wie heute. `/bilder/groesse` leitet auf `/m/bilder/groesse` weiter, damit Lesezeichen gelten.
- In der Leiste stehen sie danach bei den Modulen, alphabetisch nach Snippets.
- Die neue Seite kann, was die alte konnte. Maßstab sind die Tests der alten Seite in `tests/Toolbox.Web.Tests`: Zu jedem gibt es danach einen Test im echten Browser, oder er steht mit
  Grund in der Liste „entfällt“ im PR.
- Entwürfe, Warteschlangen und fertige Ergebnisse überstehen einen Seitenwechsel wie heute, solange die Seite beschäftigt ist.

| Modul | Heute | Besonderes |
|---|---|---|
| `generatoren` | QR-Codes und Passwörter, nur Blazor, kein Backend | QR-Codes entstehen im Backend mit `Net.Codecrete.QrCodeGenerator`, für die Seite (`POST /qr`) und für Agenten (`generatoren_qr`) mit demselben Code, siehe [QR-Codes](#qr-codes). Passwörter entstehen nur im Browser mit `crypto.getRandomValues`, ohne Schieflage durch `%`. Die Wortliste liegt im Paket |
| `bilder` | `src/Modules/Toolbox.Bilder`, vier Seiten | `heavy`: `POST /convert`, `POST /redact`, `POST /metadata`. Magick.NET samt `Notice.txt` im Paket |
| `dokumente` | `src/Modules/Toolbox.Dokumente`, zwei Seiten | `heavy`: alle sieben Routen (`/metadata`, `/metadata/remove`, `/pdf/merge`, `/pdf/pages`, `/pdf/split`, `/pdf/rotate`, `/pdf/compress`). `qpdf` bleibt im Image |
| `dateien` | `src/Modules/Toolbox.Dateien`, eine Seite | `dataVersion` 1, `cleanupHours` 1. Einstellungen `maxFileMegabytes` (1 bis 1048576, Vorgabe 1024), `maxUserMegabytes` (1 bis 1073741824, Vorgabe 10240), `days` (1 bis 3650, Vorgabe 7). Inhalte in `<Datenordner>/dateien`. Lädt mit `download` herunter |

### QR-Codes

Geändert am 27.12.2026 auf Wunsch des Nutzers: Agenten sollen QR-Codes erzeugen können. Damit es dafür **eine** Logik gibt und nicht zwei, nimmt auch die Seite das
Backend. Verworfen: eine JavaScript-Bibliothek für die Seite, daneben .NET für MCP.

- `POST /api/generatoren/qr` nimmt `kind` (`address`, `wifi`, `contact`, `text`) und die Felder dazu und antwortet mit JSON: `content` (Text im Code), `svg` und `png` (Base64). Eine Antwort reicht
  so für Vorschau und beide Downloads. Ungültige oder zu lange Eingaben ergeben 400 mit den Texten von heute.
- Das Werkzeug `generatoren_qr` nimmt dieselben Angaben, dazu `format` (`svg` als Vorgabe oder `png` als Base64). Es ändert nichts, ist also ein Lesewerkzeug.
- Inhalte, auch WLAN-Passwörter, gehen damit an den Server. Sie stehen nur im Body, nie in Adresse, Log oder Entwurf, und werden nirgends gespeichert. Der Hinweis „Created in the browser, nothing is transmitted.“ gilt
  für QR-Codes nicht mehr und wird ersetzt. Bei Passwörtern gilt er weiter.

Sind noch alte Einstellungen `Dateien__…` gesetzt, wirken sie nicht mehr. Der Kern nennt sie beim Start als Warnung mit dem neuen Namen, sobald `dateien` als Paket
installiert ist. Vorher gelten sie noch.

## Zuerst ausprobieren

Diese Annahmen tragen den Entwurf und sind ungeprüft. Jede gehört einem Paket im Bauplan und kommt dort **vor** dem eigentlichen Bauen. Fällt eine, wird
der Entwurf geändert und nicht umgangen.

| Annahme | Falls nicht |
|---|---|
| Core, fünf wache Module und eine schwere Aufgabe passen in 768 MB. Vermutung: knapp oder zu viel, denn jeder .NET-Prozess braucht Speicher für sich. **Gefallen,** siehe [Speicher und Warten](#speicher-und-warten) | Vor jeder schweren Aufgabe legt der Kern die Module schlafen, die gerade nichts tun, außer dem gefragten |
| `Toolbox.Worker` mit Magick.NET und mit `qpdf` läuft unter Landlock, als Kind eines Moduls und mit `TOOLBOX_TEMP` als Zwischenordner. **Hält,** nur `oom_score_adj` lässt sich dort nicht setzen | Starter oder Umgebung des Kindprozesses anpassen, nie die Abschottung lockern |
| Ein Download aus dem Rahmen klappt in Chromium und WebKit trotz der Kopfzeile `Content-Security-Policy: sandbox`, die der Kern Antworten von Modulen gibt | bei Antworten mit `Content-Disposition: attachment` zusätzlich `allow-downloads` |
| Ein versteckter iframe lädt in Chromium und WebKit weiter hoch und runter | aus dem Bild schieben statt `display: none` |
| Paket `bilder` für beide Architekturen bleibt unter 200 MB | `arch` je Paket, dann muss `katalog.py` zwei Pakete bauen |

**Ergebnis der Versuche zu Seiten (Paket E, 27.12.2026, Chromium und WebKit von Playwright, HTTPS, über den ganzen Kern):**

- **Download: hält.** Die CSP `sandbox` an der Antwort stört nicht, `allow-downloads` ist nicht nötig. 1 GB mit `Content-Length` kommt ganz an, in Chromium in 11 s, in
  WebKit in 36 s, der Download beginnt nach höchstens 0,2 s. Nennt die Antwort mit `attachment` einen Namen, geht er dem aus dem Aufruf vor.
- **Neu gefunden:** Leitet das Modul einen Download zu einer fremden Adresse um, verlässt der ganze Tab die Toolbox, in beiden Browsern. Deshalb steckt der Link in einem eigenen,
  versteckten iframe der Toolbox. Dort sperrt die vorhandene CSP `frame-src 'self'` das Ziel, bevor es angefragt wird. Das allein genügt nicht: WebKit beendet dabei manchmal
  seinen Netzwerkprozess und reißt Uploads in anderen Tabs mit. Deshalb reicht der Kern Umleitungen eines Moduls bei einer Browser-Sitzung gar nicht erst weiter (502), der iframe
  bleibt als zweite Sicherung.
- **Antwortet das Modul mit einem Fehler,** meldet Chromium einen gescheiterten Download. WebKit speichert die Fehlermeldung als Datei.
- **Versteckter iframe: hält.** Fünf Minuten mit `display: none`, Teile zu 1 MB nacheinander: Chromium 6595 Teile, längste Lücke 0,5 s, WebKit 7058 Teile, längste Lücke 0,8 s, kein
  Fehler. Uhren laufen weiter wie sichtbar (10 je Sekunde), nur `requestAnimationFrame` steht in Chromium still.
- **Tab im Hintergrund, Chromium: hält.** 300 s lang 38 MB/s, längste Lücke 1,3 s; in den 120 s danach 3,8 MB/s, längste Lücke 6,2 s. Kein Fehler. Ob das Drosselung oder die Last auf dem Rechner war, ist offen. `setInterval` feuert dort aber nur noch einmal je Sekunde und später einmal je Minute. Ein Upload darf
  seinen Takt also nicht aus Uhren nehmen. In WebKit nicht geprüft, Playwright kennt dort keine Tabs im Hintergrund.

## Fertig, wenn

1. `src/Modules` ist leer. Ein frisches Image installiert `bilder`, `dateien`, `dokumente`, `generatoren` und `snippets` von selbst, `/health` ist `Healthy`.
2. entfällt, noch nichts deployed
3. Alle Backend-Tests der drei Module laufen gegen die Pakete, ohne geänderte Erwartungen an Routen, Texte und Werkzeuge.
4. Zwei gleichzeitige Umwandlungen, eine in Bilder und eine in Dokumente, rechnen nachweislich nacheinander.
5. Im Container mit der Vorgabe aus `compose.example.yml` läuft das größte erlaubte Bild durch, während alle fünf Module arbeiten und eine Datei hochlädt. Kein Prozess stirbt am Speicher. 1536 MB sind das
   empfohlene Minimum. Mit 768 MB gehen große Bilder noch, solange die übrigen Module nichts tun und nichts hochlädt, das größte Bild mit Transparenz nach WebP aber nicht
   (entschieden vom Nutzer nach den Messungen, 27.12.2026).
   *Gemessen in Paket B: mit 1536 MB erfüllt. Mit 768 MB scheitert das größte Bild auch allein, wie auf `origin/main`.*
6. Eine Datei mit 1 GB lädt hoch, während der Nutzer zu einer anderen Seite und zurück wechselt, und danach wieder herunter, ohne dass der Speicher des Tabs mitwächst.
7. Ein Testmodul mit öffentlichen Routen: An Port 8082 antwortet nur, was im Manifest steht; am normalen Port nichts davon.
8. `docs/modul-vertrag.md` beschreibt genau Vertrag 1.0, jedes Beispiel darin läuft. Die ganze Suite ist grün.

## Danach

In dieser Reihenfolge, je mit eigenem Plan:

1. **Eigenes Repository für die Module,** eines für alle fünf. Vorher zu lösen: SDK für C# und Baukasten als Paket mit Version statt Verweis auf den Quellcode; das Image holt fertige Pakete in festgelegter
   Version; die Tests der Module brauchen den Kern als Testpaket oder Image; der Katalog entsteht im neuen Repository. Neue Module entstehen dann gleich dort.
2. **Skill `neues-modul`** nach dem Vertrag 1.0: Gerüst auch für Module nur mit Seite, Auftragsvorlage mit „Fertig, wenn“ und festem Abschlussbericht, lokale Vorschau, Regeln für
   gemeinsame Dateien und für mitgelieferte JavaScript-Bibliotheken. Wichtig: Ein Merge auf `main` mit höherer `version` **veröffentlicht** ein Modul.
3. **Probe mit zwei Agenten zugleich:** ein Modul nur mit Seite (JSON und YAML prüfen) und eines mit Prozess und Netz (DNS).
4. **Kernseiten in JavaScript**, Blazor fällt weg. Sie benutzen den Baukasten, sprechen aber direkt mit der API des Kerns. Das Modul-SDK kommt dafür nicht in Frage: Es
   gibt absichtlich keinen Zugang zu Verwaltung, Tokens und Anmeldung.
5. Kurzlinks und Secret Drop.

**Backlog:** Weg für Module im Kern entfernen. Module auf Windows und Mac abschotten. Pakete mit Bibliotheken für Windows und macOS bauen. `qpdf` ins Paket
`dokumente` statt ins Image.
