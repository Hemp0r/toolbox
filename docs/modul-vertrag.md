# Vertrag für Module im eigenen Prozess

Das ist Vertrag 1.0. Alle Module, die mit der Toolbox kommen, laufen danach. Ihr Quelltext liegt in
[toolbox-module](https://github.com/Hemp0r/toolbox-module).

Ein Modul im eigenen Prozess ist ein Paket: ein Programm für .NET 11 und eine Datei `module.json`. Der Kern startet es, wenn
jemand es braucht, spricht mit ihm HTTP über einen Unix-Socket und schottet es ab. Mit `Toolbox.Module` und
`ModuleProgram.RunAsync` ist das alles schon erledigt, das Modul selbst schreibst du dann wie in
[Ein Modul schreiben](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md). Diese Seite beschreibt, was dahinter passiert, auch für Module ohne dieses SDK.

**Installiere nur Module, denen du vertraust.** Der Schutz unten begrenzt Schaden, er macht aus einem bösartigen Modul kein
harmloses.

## Paket

```text
module.json          Pflicht
Mein.Modul.dll       "run", im Wurzelverzeichnis, daneben alles, was sie braucht
bin/                 eigene Programme, nur sie bekommen das Recht zum Ausführen
web/index.html       "page", in einem Unterordner, nicht in bin/
```

Höchstens 200 MB gepackt, 1 GB entpackt und 10.000 Dateien. Pfade nach außen, Verknüpfungen und ein Ordner `_toolbox` sind
nicht erlaubt, ebenso wenig zwei Namen, die sich nur in Groß- und Kleinschreibung unterscheiden.

### Bauen und hochladen

Ein Paket ist eine ZIP-Datei, `module.json` liegt darin ganz oben, nicht in einem Ordner:

```bash
dotnet publish Mein.Wetter -c Release -o paket
(cd paket && zip -r ../wetter-1.4.0.zip .)
```

Module in `toolbox-module` packt schon der [Build](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md#4-ausliefern).

Admins laden sie auf der Seite „Module“ hoch, wenn der Betreiber das
[erlaubt hat](authelia.md#module-installieren). Vor dem Installieren sehen sie Name, Beschreibung, Rechte, Downloads und
Rollen. Ein Update hat eine höhere `version`; bringt es neue Rechte, öffentliche Wege oder Downloads mit, fragt die Toolbox
erneut.

### module.json

```json
{
  "contract": "1.0",
  "id": "wetter",
  "name": "Wetter",
  "description": "Shows the forecast.",
  "version": "1.4.0",
  "run": "Mein.Wetter.dll",
  "page": "web/index.html",
  "dataVersion": 3,
  "cleanupHours": 24,
  "rights": ["network"],
  "translations": {
    "de": { "description": "Zeigt die Vorhersage." }
  }
}
```

| Feld | Pflicht | Bedeutung |
|---|---|---|
| `contract` | ja | kleinste Version dieses Vertrags, die das Modul braucht |
| `id` | ja | `a-z` und `0-9`, beginnt mit einem Buchstaben, höchstens 32 Zeichen, keine reservierte ID |
| `name`, `description` | ja | höchstens 40 und 200 Zeichen, auf Englisch |
| `version` | ja | genau drei Zahlen |
| `arch` | | `amd64` oder `arm64`, wenn das Paket nur dort läuft |
| `run` | `run` oder `page` | Name einer DLL im Wurzelverzeichnis. Ohne sie hat das Modul weder API noch Daten |
| `page` | `run` oder `page` | Startdatei der Webseite, endet auf `.html`. Alles in ihrem Ordner gilt als öffentlich |
| `dataVersion` | | Stand der Daten, ganze Zahl ab 1. Ohne sie speichert das Modul nichts |
| `cleanupHours` | | so oft räumt das Modul auf, 1 bis 168 |
| `os` | | wo das Modul läuft: `linux`, `windows` und `macos`, mindestens eines, jedes nur einmal. Ohne Angabe mit `run` nur `linux`, sonst überall. Die Toolbox selbst ist immer `linux`: Mit `run` und ohne `linux` lehnt sie das Paket ab |
| `serverOnly` | | `true`, wenn das Modul nur auf einem Server Sinn ergibt. Auf dem Server ohne Wirkung |
| `rights` | | `network`: Verbindungen nach außen. `public`: Wege ohne Anmeldung, siehe [Öffentliche Routen](#öffentliche-routen). Jedes nur einmal |
| `heavy` | | Routen, die viel Speicher oder Rechenzeit brauchen, siehe [Schwere Aufgaben](#schwere-aufgaben). Höchstens 20 Einträge wie `POST /convert`, ab `/api/<id>`. Methode `GET`, `POST`, `PUT`, `PATCH` oder `DELETE`, der Weg aus `a-z`, `0-9`, `-` und `/`, ohne Platzhalter und ohne `/` am Ende. `/` allein ist `/api/<id>` selbst. Nur mit `run` |
| `settings` | | Zahlen, die der Betreiber ändern kann, siehe [Einstellungen](#einstellungen). Höchstens 20, je `id` (`a-z`, `A-Z`, `0-9`, am Anfang klein, höchstens 32 Zeichen), `type` (immer `number`), `min`, `max` und `default`. Alles ganze Zahlen, vom Betrag höchstens 2^53−1. Zwei `id` dürfen sich nicht nur in Groß und Klein unterscheiden. Nur mit `run` |
| `public` | mit dem Recht `public` | die Wege dazu, 1 bis 20. `method` ist `GET` oder `POST`, `path` hat 1 bis 5 Teile, jeder fest (`a-z`, `0-9`, `-`, `.`) oder ganz ein Platzhalter wie `{key}` (`a-z`). `maxBytes` gibt es nur bei `POST`: 1 bis 1.000.000, sonst 4.096. Ohne das Recht fehlt das Feld. Nur mit `run` |
| `roles` | | höchstens 20, je `id`, `name` und `description`, siehe [Rollen](#rollen) |
| `downloads` | | Programme zum Nachladen, je `name`, `arch`, `os` (sonst `linux`), `url` (https), `sha256` und `size` (höchstens 200 MB). Der Server nimmt nur die für `linux` |
| `translations` | | `name`, `description` und `roles` in anderen Sprachen, siehe [Sprachen](#sprachen). |

Die Datei ist höchstens 256 KB groß. Der Kern liest sie streng: Ein unbekanntes Feld ist ein Fehler.

## Start und Ende

Der Kern startet `dotnet <run>`. Im Arbeitsordner und in der Umgebung ist nichts von seinen eigenen Einstellungen:

| Variable | Inhalt |
|---|---|
| `TOOLBOX_MODE` | `serve` oder `migrate` |
| `TOOLBOX_SOCKET` | Pfad des Unix-Sockets, an dem das Modul HTTP/1.1 spricht |
| `TOOLBOX_SECRET` | bei jedem Start neu |
| `TOOLBOX_DATA` | Ordner für Daten, bleibt erhalten |
| `TOOLBOX_TEMP` | Ordner für Zwischendateien, bei jedem Start leer, klein und im Arbeitsspeicher |
| `TOOLBOX_SETTINGS` | die [Einstellungen](#einstellungen) als JSON; fehlt, wenn das Modul keine hat |
| `TOOLBOX_PUBLIC_URL` | Adresse für [öffentliche Routen](#öffentliche-routen), etwa `https://link.example.com`, ohne `/` am Ende. Fehlt ohne das Recht `public` und ohne `Share__Url` |

Dazu `PATH`, `HOME`, `TMPDIR`, `SQLITE_TMPDIR`, gegebenenfalls `TZ` und Einstellungen für .NET. Der Heap ist auf 256 MB
begrenzt.

- **`serve`:** Bereit ist das Modul, sobald `GET /_toolbox/info` antwortet. Dafür hat es 20 Sekunden.
- **`migrate`:** Das Modul richtet seine Daten ein und endet mit 0. Danach liegt in `TOOLBOX_DATA` die SQLite-Datei
  `module.db`, und `PRAGMA user_version` darin ist die `dataVersion`. Sie muss in der Datei selbst stehen, nicht nur in einer
  `-wal` daneben, und die Datei darf keine Verknüpfung sein. Trag den Stand zuletzt ein: Solange er 0 ist, ruft der Kern
  `migrate` erneut auf, etwa nach einem Abbruch. Dafür sind 10 Minuten Zeit.

  Bei einem Update findet `migrate` die Daten **irgendeiner** früheren Version vor, nicht nur der letzten. Vorher sichert der
  Kern `module.db`, sonst nichts, und spielt sie zurück, wenn etwas schiefgeht. Deshalb darf `migrate` andere Dateien in
  `TOOLBOX_DATA` nicht ändern oder löschen, nur neue anlegen. Aufräumen gehört in den normalen Betrieb danach.
- **Ende:** Schließt sich die Standardeingabe, beendet sich das Modul. Nach 10 Sekunden beendet es der Kern hart. Das passiert
  nach 10 Minuten ohne Anfrage, beim Abschalten und beim Ende des Kerns. Mit dem Modul enden im Image auch alle Programme,
  die es gestartet hat.
- **Ausgabe:** Beide Ausgaben landen im Log der Toolbox, je Zeile höchstens 2.000 Zeichen, höchstens 100 Zeilen je Minute.
  Schreib dort keine Geheimnisse hinein.
- **Beim ersten Mal** startet der Kern ein neues Modul von sich aus im Hintergrund, richtet seine Daten ein und fragt nach
  seinen Werkzeugen. KI-Agenten sehen sie erst danach. Scheitert es, versucht er es später wieder. Anfragen kommen schon
  vorher an, sobald das Modul bereit ist.
- Startet ein Modul dreimal in Folge nicht, versucht es der Kern nur noch einmal je Minute, und `/health` meldet `Degraded`.

Ein Modul kann also jederzeit enden. Was bleiben soll, gehört sofort in `TOOLBOX_DATA`.

## Anfragen

Alles unter `/api/<id>/` reicht der Kern mit unverändertem Pfad weiter. Anmeldung, Herkunft und Zugriff hat er dann schon
geprüft. **Jede** Anfrage ohne das richtige `Toolbox-Secret` beantwortet das Modul mit 403, denn andere Module erreichen den
Socket auch.

| Kopfzeile | Inhalt |
|---|---|
| `Toolbox-Secret` | wie `TOOLBOX_SECRET`; in gleichbleibender Zeit vergleichen |
| `Toolbox-User` | ID des Nutzers (GUID). Danach trennst du die Daten der Nutzer |
| `Toolbox-User-Name` | sein Name in Prozentschreibweise, nur zum Anzeigen |
| `Toolbox-Caller` | `session` (Browser), `token` (API) oder `agent` (KI-Agent), bei [öffentlichen Routen](#öffentliche-routen) `public` |
| `Toolbox-Roles` | IDs seiner [Rollen](#rollen), mit Komma getrennt; leer, wenn er keine hat |
| `Accept-Language` | wie vom Client, bei Werkzeugen von KI-Agenten schon `en` oder `de`, siehe [Sprachen](#sprachen) |

Von außen kommt keine Kopfzeile mit `Toolbox-` durch, ebenso wenig `Cookie`, `Authorization` und `Host`.

- **Anfrage:** höchstens 30 MB. Nach dem Ende des Hochladens hat das Modul 90 Sekunden bis zum Anfang der Antwort, sonst
  bekommt der Nutzer 504.
- **Erst lesen, dann antworten:** Der Kern nimmt die Antwort erst an, wenn die Anfrage ganz beim Modul ist. Wer schon beim Lesen
  viel zurückschreibt, blockiert sich selbst bis zu den 90 Sekunden.
- **Antwort:** Der Kern reicht sie Stück für Stück weiter. Ohne `Content-Length` endet sie nach 10 Minuten, denn dann soll der
  Browser neu anfragen und zeigen, dass er noch darf. Mit `Content-Length` gibt es keine Grenze.
- **Kopfzeilen der Antwort:** Durch kommen nur `Accept-Ranges`, `Allow`, `Content-Disposition`, `Content-Encoding`,
  `Content-Language`, `Content-Length`, `Content-Location`, `Content-Range`, `Content-Type`, `ETag`, `Expires`,
  `Last-Modified`, `Location`, `Retry-After`, `Vary` und `X-Accel-Buffering`, und nur mit ASCII-Zeichen. Eigene Angaben
  gehören in den Inhalt. **Gesetzt** werden `Cache-Control: no-store`, `X-Content-Type-Options: nosniff` und eine CSP, mit der
  eine HTML-Antwort nichts ausführen kann.
- **Weiterleitungen** (Status 300 bis 399 außer 304) kommen nur bei Anfragen mit Token an. Ein Browser bekommt stattdessen 502.
- WebSockets gibt es nicht.
- **Fehler** sind [Problem Details](https://www.rfc-editor.org/rfc/rfc9457) mit einem `detail`, das der Nutzer versteht.

## Schwere Aufgaben

Schwer ist eine Anfrage, wenn sie mehr als etwa 100 MB Speicher braucht, länger als ein paar Sekunden rechnet oder eine fremde Datei
an eine Bibliothek in C gibt. Ihre Route steht im Manifest unter `heavy`:

```json
"heavy": ["POST /convert"]
```

Über alle Module rechnet immer nur **eine** zugleich, denn der Speicher gehört allen.

- **Vergleich:** Der Kern löst den Pfad auf wie ein Webserver. Groß und Klein, doppelte `/` und ein `/` am Ende zählen nicht, `HEAD`
  gilt als `GET`. Alles darunter, etwa `/convert/x`, ist ein anderer Weg.
- **Warten:** Der Kern holt den Platz, bevor er das Modul weckt oder ihm etwas schickt. Nach 30 Sekunden antwortet er selbst mit 503 und
  `Retry-After`. Eine Seite versucht es dann von allein noch einmal.
- **Frist:** Vom Eintreffen der Anfrage bis zum Anfang der Antwort vergehen höchstens 90 Sekunden, Warten, Wecken und Hochladen
  eingeschlossen. Danach darf jedes weitere Stück der Antwort 90 Sekunden dauern. `Toolbox-Heavy: <Sekunden>` sagt dem Modul, wie lange der
  Kern noch auf den Anfang wartet. Gib etwas früher auf, dann liest der Nutzer deinen Text und nicht 504.
- **Abholen:** Auch der Nutzer hat eine Frist, denn bis er das ganze Ergebnis hat, ist der Platz belegt: 30 Sekunden für jedes Stück (höchstens
  80 KB) und 3 Minuten für alle zusammen. Solange das Modul noch rechnet, zählt nicht mit. Für 25 MB reichen damit etwa 1,2 Mbit/s. Danach
  bricht der Kern die Verbindung ab. Beim Nutzer gilt der Download als gescheitert, für das Modul ist es, als wäre er gegangen.
- **Ende:** Mit dem Ende der Antwort ist der Platz frei. Beende sie erst, wenn nichts mehr rechnet. Geht der Nutzer vorher, bleiben dir
  2 Sekunden, um alles zu beenden.
- **Schlafen:** Ist der Speicher knapp, beendet der Kern vorher die anderen Module, die gerade keine Anfrage haben. Die nächste Anfrage
  startet sie wieder. Ein Modul mit laufender Anfrage beendet er dafür nie. Endet eines nicht binnen 15 Sekunden, beginnt die Aufgabe
  trotzdem.
- Andere Routen warten nie, auch nicht im selben Modul.

Rechne in einem eigenen Programm, nicht im Modul: Stürzt eine Bibliothek ab oder geht der Speicher aus, läuft das Modul weiter. Als
Kind des Moduls gelten für das Programm dieselben [Grenzen](#schutz). Zwischendateien gehören nach `TOOLBOX_TEMP` und zählen als
Arbeitsspeicher. Lösche sie gleich nach der Aufgabe. Stürzt das Modul ab, räumt der Kern sofort nur die Ordner des SDK weg, alles andere
erst beim nächsten Start.

**Mit dem SDK** macht das `IHeavyWork`:

```csharp
group.MapPost("/convert", (HttpContext http, IHeavyWork heavy, CancellationToken ct) => heavy.RunAsync(http, new HeavyJob
{
    Program = typeof(Worker),
    Arguments = ["1600"],
    MediaType = "image/jpeg",
    MaxInputBytes = 30_000_000,
    TooLarge = T($"The file is too large. The limit is 30 MB.").ToString(),
    TooSlow = T($"Resizing takes too long.").ToString(),
    Failed = T($"The picture could not be resized.").ToString(),
}, ct));
```

Es startet die DLL, in der `Worker` liegt, mit dem Body als Eingabe und schickt das Ergebnis als Antwort. Das ist dieselbe DLL wie
beim Modul, deshalb unterscheidet ihr `Main` an den Argumenten: Das Modul startet der Kern ohne.

```csharp
return args.Length > 0 ? Worker.Run(args) : await ModuleProgram.RunAsync(new HalloModule());
```

```csharp
internal static class Worker
{
    public static int Run(string[] args) => WorkerProgram.Run(args, (own, data, result) =>
    {
        if (data.Count == 0)
            throw new WorkerException(T($"The file is empty."));
        // own ist ["1600"], data die ganze Eingabe, result nimmt das Ergebnis an.
    });
}
```

- Lehne mit `WorkerException` ab, bevor etwas in `result` steht. Danach bricht die Antwort nur noch ab.
- Die Standardausgabe gehört dem Ergebnis, Fehler gehen nach `Console.Error`.
- Fehlt die Route unter `heavy`, scheitert der Aufruf, und im Log steht, welcher Eintrag fehlt.

## Einstellungen

Mit `settings` in `module.json` nennt ein Modul Zahlen, die der Betreiber des Servers ändern darf:

```json
"settings": [
  { "id": "days", "type": "number", "min": 1, "max": 3650, "default": 7 }
]
```

Der Betreiber setzt sie als [Umgebungsvariable der Toolbox](authelia.md#einstellungen-der-module), etwa
`Modules__Settings__wetter__days: "30"`. Groß und Klein zählt dabei nicht.

- **Geprüft hat der Kern:** Das Modul startet nur, wenn jeder Wert eine ganze Zahl von `min` bis `max` ist. Sonst nennt die Seite
  „Module“ den Grund, und alle anderen laufen weiter. Bringt ein Update eine Einstellung mit, zu der ein gesetzter Wert nicht passt,
  lehnt der Kern es ab, und die alte Version läuft weiter.
- **Das Modul bekommt** in `TOOLBOX_SETTINGS` immer alle seine Einstellungen mit dem geltenden Wert, als JSON: `{"days":30}`. Das gilt
  auch für `migrate`. Hat es keine, fehlt die Variable.
- Ein Wert ändert sich nur mit einem Neustart der Toolbox.
- Andere Einstellungen der Toolbox bekommt ein Modul nie, auch nicht, wenn es so heißt wie eine davon.

## Öffentliche Routen

Damit macht ein Modul einzelne Einträge ohne Anmeldung erreichbar, etwa einen Kurzlink. Es nennt dafür das Recht `public` und
jeden Weg:

```json
"rights": ["public"],
"public": [
  { "method": "GET", "path": "/s/{key}" },
  { "method": "POST", "path": "/hook/{key}", "maxBytes": 262144 }
]
```

Diese Wege gibt es nur unter der Adresse aus [`Share__Url`](authelia.md#öffentliche-links), ohne die ID des Moduls, also
`https://link.example.com/s/abc`. Unter der normalen Adresse der Toolbox gibt es sie nicht. Vor dem Installieren sieht der Admin jeden Weg, und
bringt ein Update einen neuen oder ein höheres `maxBytes` mit, fragt die Toolbox erneut.

- **Jeder Weg gehört einem Modul.** Namen von Platzhaltern und die Methode zählen dabei nicht: `/s/{key}` und `/s/{id}` sind
  derselbe. Hat ihn schon ein anderes Modul, lässt sich dieses nicht installieren. Feste Teile gehen vor Platzhalter, `/s` und
  `/{name}` dürfen also verschiedenen Modulen gehören.
- **Adresse:** Aus `/s/abc?x=1` wird beim Modul `/public/s/abc?x=1`. Im Pfad kommen nur `A-Z`, `a-z`, `0-9`, `.`, `_`, `~`, `-` und
  `/` an, ohne leere Teile, ohne `.` und `..` als Teil und ohne `/` am Ende. Alles andere ist 404. Die Abfrage geht unverändert mit.
- **Kopfzeilen:** vom Kern `Toolbox-Secret`, `Toolbox-Caller: public` und `Toolbox-Blocked-Users`, die IDs aller gesperrten Nutzer
  mit Komma getrennt, leer ohne gesperrte. Vom Besucher nur `Accept`, `Accept-Language`, `Content-Type`, `If-None-Match`,
  `If-Modified-Since`, `Range` und `User-Agent`. Einen Nutzer gibt es nicht.
- **Lange Kopfzeile:** `Toolbox-Blocked-Users` braucht 37 Zeichen je gesperrtem Nutzer. Ein Modul muss 5.000 aushalten, also
  Kopfzeilen von zusammen mindestens 200 KB. Viele Webserver nehmen von sich aus nur 8 bis 32 KB an. Das SDK für C# ist auf 256 KB eingestellt.
- **Prüfen:** Unter `/public/` nimmt das Modul nur `Toolbox-Caller: public` an und `public` nur dort, sonst antwortet es mit 403.
  Gehört ein Eintrag jemandem aus `Toolbox-Blocked-Users`, gibt es ihn nicht. Das SDK für C# erledigt das erste selbst, das zweite
  beantwortet `IsActiveAsync`.
- **Body:** nur bei `POST`, höchstens `maxBytes`. Der Kern liest ihn ganz, bevor er das Modul fragt. Ist er nach 30
  Sekunden nicht da, antwortet er mit 408. Alle Bodys, die er gerade hält, belegen zusammen höchstens 16 MB, die eines Absenders 4 MB.
  Hat das Modul einen ganz bekommen, zählt er nicht mehr. Ist kein Platz mehr, bekommt der Besucher sofort 503 mit `Retry-After`. Wer an so einen Weg meldet, sollte es also später noch einmal versuchen.
- **Antwort:** Das Modul hat 30 Sekunden bis zum Anfang. Es gelten dieselben Kopfzeilen wie bei [Anfragen](#anfragen). `no-store`,
  `noindex` und die Content Security Policy setzt der Kern: Eine Seite darf nur Skripte, Stile und Daten von derselben Adresse
  laden, keine Bilder und Formulare.
- **Fehler:** Aus 404 und 405 macht der Kern immer dieselbe Seite. Sie sieht genauso aus, wenn das Modul abgeschaltet oder entfernt
  ist. Startet es nicht, stürzt es ab oder antwortet es zu spät, sieht der Besucher eine schlichte Seite mit 503. Andere Antworten
  gehen durch, auch Weiterleitungen: Schreib dort nichts hinein, was Fremde nicht lesen sollen.
- **Grenze:** 60 Anfragen je Absender und Minute, über alle Module zusammen.

**Öffentlich machen** darf nur, wer mit einer Sitzung im Browser da ist, nie ein Token oder ein KI-Agent. Das prüft das Modul selbst, bevor
es etwas speichert: `Toolbox-Caller` ist `session`, und `TOOLBOX_PUBLIC_URL` ist gesetzt. Mit dem SDK ist das `RequireAllowed()`, siehe
[Ein Modul schreiben](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md#öffentliche-routen).

## Sprachen

Die Toolbox spricht Englisch und Deutsch. Es gilt die erste der beiden, die der Client in seiner Liste nennt, auch mit Region
wie `de-AT`, sonst Englisch. Halte es im Modul genauso, dann passt alles zusammen:

- **API:** Meldungen richten sich nach `Accept-Language`. Mit dem SDK für C# geht das [von selbst](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md#sprachen).
- **Webseite:** `language` aus dem SDK ist `en` oder `de`.
- **Nur Englisch** sind Beschreibungen für KI-Agenten, die Beschreibung der API und Ausgaben fürs Log.
- **`module.json`:** Englisch in `name`, `description` und `roles`, andere Sprachen in `translations`. Jeder Teil darf fehlen,
  dann gilt das Original:

```json
"translations": {
  "de": {
    "name": "Wetter",
    "description": "Zeigt die Vorhersage.",
    "roles": { "edit": { "name": "Bearbeiten", "description": "Darf Orte ändern." } }
  }
}
```

## Rollen

Mit `roles` in `module.json` sagt ein Modul, welche Unterschiede es zwischen Nutzern kennt, etwa „Bearbeiten“. Wer sie hat,
legen Admins für Nutzer und Gruppen fest. **Durchsetzen muss sie das Modul selbst**, bei jeder Anfrage und jedem Werkzeug: mit
dem SDK `user.HasRole("bearbeiten")`, sonst aus `Toolbox-Roles`.

- Zugriff auf das Modul gibt eine Rolle nicht. Ohne ihn kommt gar keine Anfrage an.
- Nach dem Installieren hat sie niemand, auch kein Admin. Das Modul muss auch ohne sie verständlich antworten.
- Sie gelten im Browser, mit Token und für KI-Agenten, ab der nächsten Anfrage.
- Fällt eine Rolle mit einer neuen Version weg, vergisst die Toolbox, wer sie hatte.

## Webseite

Mit `page` bekommt ein Modul einen Eintrag in der Leiste und die Adresse `/m/<id>`. Ein Modul nur mit Webseite braucht kein
`run` und besteht aus drei Dateien. `module.json`:

```json
{
  "contract": "1.0",
  "id": "zaehler",
  "name": "Counter",
  "description": "Counts how often you pressed.",
  "version": "1.0.0",
  "page": "web/index.html",
  "translations": {
    "de": { "name": "Zähler", "description": "Zählt, wie oft du gedrückt hast." }
  }
}
```

`web/index.html`:

```html
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Counter</title>
</head>
<body>
  <button id="mehr" type="button" disabled>0</button>
  <script type="module" src="zaehler.js"></script>
</body>
</html>
```

`web/zaehler.js`:

```js
import { storage } from './_toolbox/v1/sdk.js';

const button = document.getElementById('mehr');
let count = await storage.get('anzahl') ?? 0;
button.textContent = count;
button.addEventListener('click', async () => {
  await storage.set('anzahl', ++count);
  button.textContent = count;
});
// Erst jetzt, sonst ginge ein früher Klick verloren.
button.disabled = false;
```

Die Seite läuft in einem iframe ohne eigene Herkunft: Sie hat weder die Sitzung des Nutzers noch Zugriff auf den Rest der
Toolbox. Was sie braucht, erledigt für sie das SDK. Die Dateien liefert der Kern selbst, dafür startet er das Modul nicht.
**Vertrauliches gehört nicht in den Ordner von `page`:** Jeder, der das Modul benutzen darf, kann ihn ganz lesen.

### Was die Seite nicht darf

- Skripte und Stile kommen aus Dateien des Pakets. Stile dürfen auch in der Seite stehen, Skripte nicht, auch nicht als
  `onclick="…"`. `eval` geht nicht, WebAssembly schon.
- Nichts von anderen Adressen laden, auch keine Schriften und Bilder. Bibliotheken gehören ins Paket.
- `fetch`, Cookies, `localStorage`, `indexedDB`, neue Fenster und weitere iframes gehen nicht. Dafür ist das SDK da.
- Ein `<form>` darf es geben, sein `submit` verarbeitet das Skript mit `preventDefault()`.
- Ein Link mit `download` geht in Safari nicht, `save()` geht überall.
- Tickets für die Dateien gelten 8 Stunden. Lädt die Seite danach noch eigene Dateien nach, nimmt sie `file()`.

### SDK

Es liegt neben der Seite unter `_toolbox/v1/sdk.js`, mit Typen in `_toolbox/v1/sdk.d.ts`, und gehört nicht ins Paket. Fehler
sind ein `ToolboxError` mit `status`, `detail` (für Menschen) und manchmal `retryAfter` in Sekunden. Status 0 heißt: keine
Verbindung.

| Funktion | |
|---|---|
| `api.get(pfad)`, `delete`, `post(pfad, inhalt)`, `put`, `patch` | die eigene API, ab `/api/<id>/`, Pfade ohne Schrägstrich am Anfang. Ergibt eine `Response`; ein Status ab 300 wird zum Fehler. Ein gewöhnliches Objekt geht als JSON hinaus. Höchstens 30 MB, 32 Anfragen zugleich, weitere warten |
| `api.upload(pfad, datei, { method, onProgress })` | mit Fortschritt. `method` ist `POST`, wenn nichts dasteht, oder `PUT` |
| `api.stream(pfad)` | die Antwort kommt Stück für Stück, höchstens 4 zugleich, höchstens 10 Minuten |
| `file(pfad)` | eine Datei des Pakets als `ArrayBuffer`, etwa WebAssembly |
| `worker(pfad)` | ein klassischer Worker aus einer Datei ohne `import` |
| `language` | `en` oder `de`, die Sprache der Toolbox für diesen Nutzer |
| `user` | Versprechen auf `{ name, roles }`, nur für die Anzeige. Rechte prüft das Backend |
| `navigate(pfad, { replace })` | wechselt zur Unterseite `/m/<id>/<pfad>`. Danach kommt `navigate`, wie auch bei „Zurück“ |
| `on('navigate', …)`, `on('theme', …)` | den letzten Stand gibt es sofort. Zurück kommt das Abmelden |
| `openLink(adresse)` | zeigt dem Nutzer die Adresse und öffnet sie nach seinem Klick in einem neuen Tab |
| `storage.get`, `set`, `remove` | Einstellungen in diesem Browser, je Nutzer, zusammen 64 KB. Nichts Vertrauliches |
| `draft.get()`, `draft.set(text)` | ein ungespeicherter Text bis 1 MB. Übersteht Seitenwechsel und neue Anmeldung |
| `copy(text)` | siehe unten |
| `save(name, inhalt)` | speichert eine Datei beim Nutzer |
| `download(pfad, name)` | der Browser lädt eine Datei der eigenen API, siehe [Herunterladen](#herunterladen) |
| `busy()` | die Seite arbeitet weiter, auch wenn der Nutzer woanders ist, siehe [Beschäftigte Seiten](#beschäftigte-seiten) |
| `announce(text)` | Meldung für Vorleser, höchstens 200 Zeichen |
| `actions.register(id, name, lauf)` | ein Knopf über der Seite, höchstens 10. Zurück kommt das Entfernen |

- Alle Anfragen nehmen `headers` (nur `Content-Type` und `Accept`) und `signal` zum Abbrechen. Verlässt der Nutzer die Seite,
  bricht die Toolbox laufende Anfragen ab, außer die Seite ist [beschäftigt](#beschäftigte-seiten).
- Weiterleitungen gehen nicht, sie werden bei `api` zu einem Fehler 502. Von den Kopfzeilen der Antwort kommen `Content-Type`,
  `Content-Disposition`, `Content-Language`, `ETag`, `Last-Modified` und `Retry-After` an.
- Meldet sich im selben Browser jemand anderes an, bekommt die offene Seite 409, und die Toolbox lädt sie für ihn neu.
- Ist die Sitzung zu Ende, führt die Toolbox zur Anmeldung und zurück auf dieselbe Unterseite. Der Aufruf bleibt solange offen.
- **Kopieren in Safari** geht nur direkt im Klick. Muss der Text erst geladen werden, übergib das Versprechen, statt darauf zu
  warten: `copy(api.get('text').then(antwort => antwort.text()))`.
- Nach einem Update des Moduls lädt eine offene Seite nicht von selbst neu. Der Nutzer sieht einen Hinweis.

### Herunterladen

`download(pfad, name)` lässt den Browser eine Datei der eigenen API laden. Sie liegt dabei nie im Speicher, auch 1 GB nicht:

```js
import { download, ToolboxError } from './_toolbox/v1/sdk.js';

try {
  await download('files/7/content', 'Urlaub.zip');
} catch (error) {
  if (error instanceof ToolboxError)
    show(error.detail);
}
```

- Der Pfad gilt wie bei `api.get` ab `/api/<id>/`. Gefragt wird mit `GET`.
- **Der Name** aus der Antwort geht vor: `Content-Disposition: attachment; filename=…`. `name` gilt, wenn sie keinen nennt. Schick immer
  `attachment`, bei `inline` nimmt jeder Browser einen anderen der beiden Namen.
- **Fertig** ist das Versprechen, sobald der Browser beginnt. Was danach schiefgeht, erfährt die Seite nicht. Antwortet das Modul mit
  einem Fehler, zeigt Chromium einen gescheiterten Download, Safari speichert die Fehlermeldung als Datei. Ob es die Datei noch gibt,
  fragst du deshalb besser vorher.
- Mit `Content-Length` zeigt der Browser, wie weit er ist, und es gibt keine Grenze. Ohne endet die Antwort nach 10 Minuten.
- Ist die Sitzung zu Ende, führt die Toolbox zur Anmeldung. Ist inzwischen jemand anderes angemeldet, kommt 409. Geladen wird dann nichts.
- Leite nicht um, auch nicht zur eigenen API. Daraus wird ein Fehler 502.
- Höchstens zehn beginnen zugleich, der nächste Aufruf ergibt 429. Antworte bald: Fängt nach 20 weiteren die Antwort noch nicht an, bricht
  der Browser sie ab, spätestens nach 3 Minuten.
- Ist die Seite gerade unsichtbar, kommt 409.

Was die Seite selbst erzeugt hat, speichert `save()`.

### Beschäftigte Seiten

Wechselt der Nutzer in der Toolbox zu einer anderen Seite, schließt sie die Seite des Moduls und bricht deren Anfragen ab. Läuft noch
etwas, meldet sich die Seite vorher als beschäftigt. Dann arbeitet sie unsichtbar weiter:

```js
import { api, busy } from './_toolbox/v1/sdk.js';

const done = busy();
try {
  await api.upload('files/7/content', part, { method: 'PUT' });
  list.append(name);
} finally {
  done();
}
```

- `busy()` ergibt die Funktion, die das beendet. Sie zweimal aufzurufen schadet nicht. Mehrere Aufrufe zählen einzeln, die Seite ist
  erst fertig, wenn alle beendet sind.
- **`done()` kommt zuletzt.** Ist die Seite gerade unsichtbar, schließt die Toolbox sie damit sofort. Was der Nutzer noch sehen oder
  abholen soll, hält sie offen, bis er es hat. Folgt gleich die nächste Aufgabe, meldet die Seite erst diese und beendet dann die alte.
- Kommt der Nutzer zurück, sieht er dieselbe Seite wie vorher, und sie bekommt `navigate` mit der aktuellen Unterseite.
- **Unsichtbar** ergeben `navigate`, `openLink`, `copy` und `download` den Fehler 409. `announce` hat keine Wirkung, Knöpfe aus `actions`
  sind erst wieder da, wenn die Seite es ist. Alles andere geht, auch `save`.
- **Unsichtbar bekommt die Seite keine Tastatur.** Mit dem SDK hat `focus()` dann keine Wirkung, und kommt der Nutzer zurück, ist er wieder in
  dem Feld, in dem er war. Holt sich eine Seite die Tastatur trotzdem, schließt die Toolbox sie sofort und sagt es dem Nutzer: Sie läse
  sonst mit, was er woanders tippt.
- Lädt die Seite sich neu oder wechselt zu einer anderen Datei, ist sie nicht mehr beschäftigt.
- Solange etwas läuft, fragt der Browser nach, bevor er den Tab schließt oder neu lädt. Endet die Sitzung und der Nutzer bleibt auf diese
  Frage hin da, bekommt der Aufruf 401. Nach einer Anmeldung in einem anderen Tab geht es weiter.
- Meldet sich der Nutzer ab, meldet sich jemand anderes an oder ist das Modul abgeschaltet, schließt die Toolbox auch beschäftigte Seiten,
  sobald sie es erfährt. Anfragen für den falschen Nutzer lehnt sie immer ab, mit 409.
- Höchstens drei Seiten arbeiten unsichtbar. Bei der vierten schließt die Toolbox die, die am längsten unsichtbar ist, und sagt es
  dem Nutzer. Die, zu der er gerade zurückkommt, zählt nicht mit.
- In einem Tab im Hintergrund laufen Anfragen weiter, `setTimeout` und `setInterval` aber nur noch selten, in Chromium nach einigen Minuten
  einmal je Minute. Der Takt eines Uploads kommt deshalb aus den Antworten und nicht aus einer Uhr.

### Baukasten

Knöpfe, Felder, Listen, Meldungen und Rückfragen, die aussehen wie in der Toolbox, liegen in `src/Toolbox.Kit`. Das Paket
nimmt sie als eigene Kopie mit, dann ändert ein Update der Toolbox nichts daran. Der Ordner muss `kit` heißen und neben der
Seite liegen:

```xml
<None Include="…/Toolbox.Kit/*" Link="web/kit/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
```

`kit.css` bringt die Klassen mit, `kit.js` die Funktionen:

| Funktion | |
|---|---|
| `el(name, attribute, …inhalt)` | baut ein Element. Text darin bleibt immer Text, `on…` nimmt nur Funktionen |
| `message(text, { error })` | eine Meldung, die auch vorgelesen wird |
| `copyButton(lesen, { label, describedBy })` | kopiert. Klappt es nicht, zeigt er den Text mit einem zweiten Knopf |
| `confirmButton(name, frage, lauf, { describedBy })` | fragt vorher nach |
| `tabs([{ path, label }], { label })` | Reiter für die Unterseiten. Der aktive folgt `navigate` |
| `dropZone({ label, hint, accept, multiple, paste, onFiles })` | Dateien auswählen, hineinziehen oder einfügen |
| `progress(label)` | ein Fortschrittsbalken: `{ element, set(fertig, gesamt), wait(), finish(text, { error }) }` |
| `size(bytes)` | `1.5 KB`, auf Deutsch `1,5 KB` |

| Klasse | |
|---|---|
| `kit-button`, dazu `primary` oder `danger` | Knopf. `disabled` und `aria-disabled="true"` sehen gleich aus |
| `kit-buttons` | mehrere Knöpfe nebeneinander |
| `kit-form`, `kit-field` | Formular, und darin ein `<label>` mit Eingabefeld |
| `kit-choice` | `<fieldset>` mit Radioknöpfen oder Haken, jeder in seinem `<label>` |
| `kit-list`, `kit-text` | Liste, und darin der Text, der den Platz bekommt |
| `kit-note` | kleiner grauer Text, in `kit-choice` als Erklärung darunter |
| `kit-reader` | nur für Vorleser, etwa ein `<legend>`, den man nicht zu sehen braucht |

```html
<fieldset class="kit-choice">
  <legend>Target format</legend>
  <label><input type="radio" name="format" checked aria-describedby="keep">As before</label>
  <label><input type="radio" name="format">JPEG</label>
  <span class="kit-note" id="keep">“As before” leaves JPEG, PNG and WebP as they are.</span>
</fieldset>
```

Reiter, Ablage, Fortschritt und Größe zusammen:

```js
import { api, on } from './_toolbox/v1/sdk.js';
import { dropZone, el, progress, size, tabs } from './kit/kit.js';

const list = el('ul', { class: 'kit-list' });
const zone = dropZone({
  label: 'Choose PDFs',
  hint: 'or drag them here, up to 30 MB each',
  accept: '.pdf,application/pdf',
  onFiles: files => files.forEach(upload),
});
document.body.prepend(
  tabs([{ path: '', label: 'Upload' }, { path: 'settings', label: 'Settings' }], { label: 'Tools' }), zone, list);
on('navigate', path => { zone.hidden = path === 'settings'; });

async function upload(file) {
  const bar = progress(file.name);
  list.append(el('li', null, el('div', { class: 'kit-text' }, bar.element)));
  try {
    await api.upload('files', file, { onProgress: bar.set });
    bar.finish(`${file.name}, ${size(file.size)}`);
  } catch (error) {
    bar.finish(error.detail, { error: true });
  }
}
```

- **Ausblenden:** `hidden` wirkt bei jeder Klasse.
- **Mehrere gleiche Knöpfe,** etwa in jeder Zeile einer Liste: `describedBy` ist die `id` des Textes, der sagt, worum es geht.
- **`tabs`** wechselt nur die Adresse. Was darunter steht, tauscht die Seite in `on('navigate', …)` aus. Bau die Reiter einmal und lass sie stehen: Einmal
  entfernt, folgen sie der Adresse nicht mehr.
- **`onFiles`** bekommt immer ein Array mit mindestens einer Datei. Ordner und falsche Typen lehnt die Ablage selbst ab und sagt es. `accept` nennt am
  besten Endungen **und** MIME-Typen. Kennt der Browser den Typ einer Datei nicht, geht sie durch: Prüfen muss das Backend ohnehin.
- **`multiple: false`** gilt nur für den Dialog. Hineingezogen oder eingefügt kommen auch mehrere an, damit die Seite sagen kann, ob die erste gilt oder
  keine.
- **Einfügen** gilt für die ganze Seite und geht an die erste sichtbare Ablage. Text in einem Textfeld bleibt, was er ist. `paste: false` schaltet es ab.
- **`hint`** darf auch ein Element sein, dessen Text sich später ändert. Den Knopf der Ablage gibt `zone.querySelector('button')`, etwa für den Fokus.
- **Arbeitet ein Knopf gerade,** nimm `aria-disabled="true"` und übergeh weitere Klicks im Skript. Mit `disabled` verlöre er den Fokus.
- **`wait()`** zeigt „Wartet, eine andere Aufgabe läuft gerade“, für 503 mit `retryAfter`. Vorgelesen wird es je Balken nur einmal, `set` beendet die Anzeige.
  Warten und wiederholen muss die Seite selbst, und zwar **ohne** `onProgress`: Der Kern hält auch den nächsten Versuch bis zu 30 Sekunden fest, und
  mit Prozenten vom Hochladen wäre „Wartet“ so lange weg. Wann sie dran ist, erfährt die Seite nicht, „Wartet“ bleibt deshalb bis zur Antwort stehen:

  ```js
  async function convert(file, bar, signal) {
    for (;;) {
      try {
        return await api.post('convert', file, { signal });
      } catch (error) {
        if (error.status !== 503 || !error.retryAfter)
          throw error;
        bar.wait();
        await new Promise(done => setTimeout(done, error.retryAfter * 1000));
      }
    }
  }
  ```

  Bricht der Nutzer mit `signal` ab, endet die Schleife beim nächsten Versuch. `bar.finish('Cancelled')` darf die Seite sofort zeigen.
- **`set`** geht auch rückwärts, `gesamt` ist `null`, solange es unbekannt ist. Vorgelesen wird in Schritten von 25 %. **`finish`** gehört
  immer ans Ende, auch nach Fehler und Abbruch: Es ersetzt den Balken durch den Text und liest ihn vor. Danach ändert sich nichts mehr, ein neuer Versuch nimmt
  einen neuen Balken.

Meldungen, Kopieren und Rückfragen auf einer ganzen Seite zeigt `tests/Toolbox.TestPackage/web`.

### Was offen bleibt

- Eine Seite kann den Browser des Nutzers belasten.
- Kleine Datenmengen könnte sie womöglich doch hinausschicken, über Namensauflösung oder WebRTC. Kein Browser sperrt das
  zuverlässig.
- Browser von vor 2023 sagen der Toolbox nicht, woher eine Anfrage kommt. Dort kann eine Seite über Bilder und Skripte lesende
  Anfragen an die Toolbox auslösen, die Antwort aber nicht lesen.
- Sie kann aussehen wie die Toolbox selbst. Passwörter fragt die Toolbox nie auf einer Seite ab.

## Interne Aufrufe

Unter `/_toolbox/` ruft nur der Kern auf. Lehne dort mit 403 ab, was `Toolbox-Caller: session` oder `token` trägt.

**`GET /_toolbox/info`** beschreibt das Modul. ID und Version müssen zu `module.json` passen. Der Kern hebt die Antwort auf,
sie muss bei jedem Start gleich sein. Höchstens 1 MB.

```json
{
  "id": "wetter",
  "version": "1.4.0",
  "tools": [
    {
      "name": "wetter_heute",
      "description": "Tells the weather for a place.",
      "writes": false,
      "destructive": false,
      "inputSchema": {
        "type": "object",
        "properties": { "ort": { "type": "string", "description": "Name of the place" } },
        "required": ["ort"]
      }
    }
  ]
}
```

Ohne Werkzeuge für KI-Agenten bleibt `tools` leer. Namen beginnen mit `<id>_`, erlaubt sind `a-z`, `0-9` und `_`, höchstens 64
Zeichen. Stimmt einer nicht, läuft das ganze Modul nicht.

**`POST /_toolbox/tools/<name>`** führt ein Werkzeug aus, für den Nutzer in `Toolbox-User` und mit `Toolbox-Caller: agent`.

```text
{"ort": "Kiel"}
→ 200 "Rain, 8 degrees"        Text oder beliebiges JSON, höchstens 10 MB
→ 204                          kein Ergebnis
→ 404 {"detail": "This place does not exist."}     als application/problem+json
```

Das `detail` liest der Agent. Bei jeder anderen Antwort erfährt er nur, dass etwas schiefging. Er hat 90 Sekunden Geduld.

**`POST /_toolbox/cleanup`** kommt ohne Nutzer, beim Start der Toolbox und dann alle `cleanupHours` Stunden, bei einem neuen
Modul erst nach dem Einrichten. Antwort 204, nach
höchstens 10 Minuten.

**`GET /_toolbox/openapi.json`** ist freiwillig und beschreibt die API als OpenAPI 3, höchstens 1 MB. Der Kern holt sie einmal
zusammen mit `/_toolbox/info` und zeigt sie unter `/docs`, für alle, die das Modul benutzen dürfen. Dort läuft sie mit der Anmeldung des
Nutzers, deshalb bleibt nur:

- Routen unter `/api/<id>`, ohne `%`, leere Teile, `.` und `..`, mit Text, Parametern, Body und Antworten
- Schemas aus `components`. `$ref` zeigt nur auf diese, überall sonst fällt es weg
- Texte ohne HTML und Links: `<` und `>` werden zu `‹` und `›`, Adressen bekommen ein Leerzeichen
- bei Teilen der Adresse nur Name, Text und Typ, keine Beispiele und Vorgaben

Titel und Version kommen aus `module.json`. Server, Anmeldung, Callbacks und Erweiterungen (`x-…`) übernimmt der Kern nie. Ist die
Beschreibung kaputt, fehlt sie in `/docs`, und der Grund steht im Log. Das Modul läuft trotzdem.

## Schutz

Vor dem Start sperrt ein kleines Programm das Modul mit Landlock ein, einer Funktion des Linux-Kernels:

| | Erlaubt |
|---|---|
| `/usr`, eigenes Paket | lesen, ausführen |
| `/etc`, `/proc` | lesen |
| `TOOLBOX_DATA`, `TOOLBOX_TEMP` | lesen, schreiben. Nicht: Programme direkt daraus starten, Verknüpfungen, Pipes |
| alle anderen Dateien, auch die des Kerns und anderer Module | nichts |
| TCP | nichts; mit dem Recht `network` Verbindungen nach außen, nie einen Port öffnen |
| Signale | nur an eigene Prozesse |

Was davon wirkt, hängt vom Kernel ab: Dateien ab 6.2, TCP ab 6.7, Signale ab 6.12. Dazu muss Landlock im Kernel eingeschaltet
sein, und das ist es nicht überall, vermutlich auch nicht bei Unraid. Der Kern probiert es beim Start aus, und auf der Seite
„Module“ steht unten, was geht. Fehlt
der Schutz der Dateien, laufen nur Module, die mit dem Image kamen, mit einer Warnung im Log. Alle anderen, auch die aus
fremden Repositories, brauchen `Modules__AllowUnprotected=true`, siehe [Einstellungen](authelia.md).

**Was offen bleibt, auch mit vollem Schutz:**

- UDP, also auch DNS. Damit ließen sich Daten hinausschicken.
- Alle Module laufen unter demselben Nutzer wie der Kern. Ein Modul kann fremde Dateien nicht lesen oder ändern, aber
  ihre Rechte verstellen und so die Toolbox stören.
- Ein Modul kann Prozessor und Speicher des Containers belasten. Wird der Speicher knapp, trifft es zuerst die Module.
  Es kann auch die Platte, den gemeinsamen Platz für Zwischendateien und die erlaubte Zahl der Prozesse aufbrauchen.
- Fremden Code kann ein Modul auf Umwegen auch aus seinen Daten ausführen. Für ihn gilt dann dieselbe Sperre.
- Mit `network` erreicht ein Modul auch dein Heimnetz.

## toolbox.json

Damit bietet ein Repository Module an. Die Datei liegt oben im Repository. Trägt ein Admin
`https://github.com/berta/toolbox-wetter` ein, holt der Kern `https://github.com/berta/toolbox-wetter/raw/HEAD/toolbox.json`, mit
`#dev` am Ende `…/raw/dev/toolbox.json`. Diesen Aufbau kennen GitHub und Forgejo; Weiterleitungen folgt er.

```json
{
  "format": 1,
  "name": "Bertas Module",
  "modules": [
    {
      "id": "wetter",
      "name": "Weather",
      "description": "The weather for your town.",
      "translations": { "de": { "name": "Wetter", "description": "Das Wetter für deinen Ort." } },
      "versions": [
        {
          "version": "1.0.0",
          "contract": "1.0",
          "url": "https://github.com/berta/toolbox-wetter/releases/download/v1.0.0/wetter-1.0.0.zip",
          "sha256": "<64 Zeichen, zum Beispiel aus sha256sum>",
          "size": 4282866
        }
      ]
    }
  ]
}
```

- `id`, `version` und `contract` müssen genau so in der `module.json` des Pakets stehen. `size` sind die Bytes der ZIP-Datei.
- `arch` (`amd64` oder `arm64`) gehört nur dazu, wenn das Paket es auch nennt. Dann je Architektur ein Eintrag.
- `translations` ist freiwillig. Ohne sie steht überall der Text, wie er da ist.
- Ein fehlerhafter Eintrag fällt weg, die übrigen gelten. Den Grund sieht der Admin bei der Quelle.
- Eine veröffentlichte Version ändert sich nie. Für alles Neue steigt `version`.
- IDs, die der Toolbox gehören, etwa `snippets`, lehnt der Kern aus fremden Repositories ab.

## Versionen

- Der Kern lädt ein Modul, wenn die Hauptversion von `contract` seiner eigenen gleicht und die Nebenversion nicht höher ist.
- Eine neue Nebenversion ergänzt nur. Module ignorieren deshalb Kopfzeilen und Variablen, die sie nicht kennen.
- Alles auf dieser Seite Zugesagte ändert sich nur mit einer neuen Hauptversion.
- `version` nennt den Stand des Moduls, `dataVersion` den seiner Daten. Ändert sich der Aufbau von `module.db`, steigt
  `dataVersion`.
