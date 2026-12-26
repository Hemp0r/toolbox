# Vertrag für Module im eigenen Prozess

**Vorläufig.** Das ist Vertrag 1.0, so weit er steht. Es fehlt noch das JavaScript-SDK für die Webseite eines Moduls, und
`page` zeigt die Toolbox noch nicht an: Ein Modul hat bisher nur API und Werkzeuge. Bis beides da ist, kann sich hier noch
etwas ändern.

Ein Modul im eigenen Prozess ist ein Paket: ein Programm für .NET 11 und eine Datei `module.json`. Der Kern startet es, wenn
jemand es braucht, spricht mit ihm HTTP über einen Unix-Socket und schottet es ab. Mit `Toolbox.Module` und
`ModuleProgram.RunAsync` ist das alles schon erledigt, das Modul selbst schreibst du dann wie in
[Ein Modul schreiben](modul-schreiben.md). Diese Seite beschreibt, was dahinter passiert, auch für Module ohne dieses SDK.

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

Admins laden sie auf der Seite „Module“ hoch, wenn der Betreiber das
[erlaubt hat](authelia.md#module-installieren). Vor dem Installieren sehen sie Name, Beschreibung, Rechte, Downloads und
Rollen. Ein Update hat eine höhere `version`; bringt es neue Rechte oder Downloads mit, fragt die Toolbox erneut.

### module.json

```json
{
  "contract": "1.0",
  "id": "wetter",
  "name": "Wetter",
  "description": "Zeigt die Vorhersage.",
  "version": "1.4.0",
  "run": "Mein.Wetter.dll",
  "page": "web/index.html",
  "dataVersion": 3,
  "cleanupHours": 24,
  "rights": ["network"]
}
```

| Feld | Pflicht | Bedeutung |
|---|---|---|
| `contract` | ja | kleinste Version dieses Vertrags, die das Modul braucht |
| `id` | ja | `a-z` und `0-9`, beginnt mit einem Buchstaben, höchstens 32 Zeichen, keine reservierte ID |
| `name`, `description` | ja | höchstens 40 und 200 Zeichen |
| `version` | ja | genau drei Zahlen |
| `arch` | | `amd64` oder `arm64`, wenn das Paket nur dort läuft |
| `run` | `run` oder `page` | Name einer DLL im Wurzelverzeichnis. Ohne sie hat das Modul weder API noch Daten |
| `page` | `run` oder `page` | Startdatei der Webseite, endet auf `.html`. Alles in ihrem Ordner gilt als öffentlich |
| `dataVersion` | | Stand der Daten, ganze Zahl ab 1. Ohne sie speichert das Modul nichts |
| `cleanupHours` | | so oft räumt das Modul auf, 1 bis 168 |
| `rights` | | nur `network`: Verbindungen nach außen |
| `roles` | | höchstens 20, je `id`, `name` und `description`, siehe [Rollen](#rollen) |
| `downloads` | | Programme zum Nachladen, je `name`, `arch`, `url` (https), `sha256` und `size` (höchstens 200 MB) |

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
| `Toolbox-Caller` | `session` (Browser), `token` (API) oder `agent` (KI-Agent) |
| `Toolbox-Roles` | IDs seiner [Rollen](#rollen), mit Komma getrennt; leer, wenn er keine hat |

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
- WebSockets gibt es nicht.
- **Fehler** sind [Problem Details](https://www.rfc-editor.org/rfc/rfc9457) mit einem `detail`, das der Nutzer versteht.

## Rollen

Mit `roles` in `module.json` sagt ein Modul, welche Unterschiede es zwischen Nutzern kennt, etwa „Bearbeiten“. Wer sie hat,
legen Admins für Nutzer und Gruppen fest. **Durchsetzen muss sie das Modul selbst**, bei jeder Anfrage und jedem Werkzeug: mit
dem SDK `user.HasRole("bearbeiten")`, sonst aus `Toolbox-Roles`.

- Zugriff auf das Modul gibt eine Rolle nicht. Ohne ihn kommt gar keine Anfrage an.
- Nach dem Installieren hat sie niemand, auch kein Admin. Das Modul muss auch ohne sie verständlich antworten.
- Sie gelten im Browser, mit Token und für KI-Agenten, ab der nächsten Anfrage.
- Fällt eine Rolle mit einer neuen Version weg, vergisst die Toolbox, wer sie hatte.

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
      "description": "Nennt das Wetter für einen Ort.",
      "writes": false,
      "destructive": false,
      "inputSchema": {
        "type": "object",
        "properties": { "ort": { "type": "string", "description": "Name des Orts" } },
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
→ 200 "Regen, 8 Grad"          Text oder beliebiges JSON, höchstens 10 MB
→ 204                          kein Ergebnis
→ 404 {"detail": "Diesen Ort gibt es nicht."}      als application/problem+json
```

Das `detail` liest der Agent. Bei jeder anderen Antwort erfährt er nur, dass etwas schiefging. Er hat 90 Sekunden Geduld.

**`POST /_toolbox/cleanup`** kommt ohne Nutzer, beim Start der Toolbox und dann alle `cleanupHours` Stunden, bei einem neuen
Modul erst nach dem Einrichten. Antwort 204, nach
höchstens 10 Minuten.

**`GET /_toolbox/openapi.json`** ist freiwillig und beschreibt die API. Der Kern benutzt es noch nicht.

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
der Schutz der Dateien, laufen nur Module, die mit dem Image kamen, mit einer Warnung im Log. Alle anderen brauchen
`Modules__AllowUnprotected=true`, siehe [Einstellungen](authelia.md).

**Was offen bleibt, auch mit vollem Schutz:**

- UDP, also auch DNS. Damit ließen sich Daten hinausschicken.
- Alle Module laufen unter demselben Nutzer wie der Kern. Ein Modul kann fremde Dateien nicht lesen oder ändern, aber
  ihre Rechte verstellen und so die Toolbox stören.
- Ein Modul kann Prozessor und Speicher des Containers belasten. Wird der Speicher knapp, trifft es zuerst die Module.
  Es kann auch die Platte, den gemeinsamen Platz für Zwischendateien und die erlaubte Zahl der Prozesse aufbrauchen.
- Fremden Code kann ein Modul auf Umwegen auch aus seinen Daten ausführen. Für ihn gilt dann dieselbe Sperre.
- Mit `network` erreicht ein Modul auch dein Heimnetz.

## Versionen

- Der Kern lädt ein Modul, wenn die Hauptversion von `contract` seiner eigenen gleicht und die Nebenversion nicht höher ist.
- Eine neue Nebenversion ergänzt nur. Module ignorieren deshalb Kopfzeilen und Variablen, die sie nicht kennen.
- Alles auf dieser Seite Zugesagte ändert sich nur mit einer neuen Hauptversion.
- `version` nennt den Stand des Moduls, `dataVersion` den seiner Daten. Ändert sich der Aufbau von `module.db`, steigt
  `dataVersion`.
