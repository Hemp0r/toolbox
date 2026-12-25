# Fundament für parallele Pakete

Stand: 25.12.2026 · Status: freigegeben · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

Mehrere neue Werkzeuge gleichzeitig bauen, ohne dass sich die PRs an gemeinsamen Dateien in die Quere kommen, und eine
Navigation, in die sie alle passen. Der PR für „Dateien“ musste neben seinem eigenen Code auch Dockerfile, Projektdatei
der Tests, `ModuleFolders`, `Website.Pages`, `MainLayout`, `ModuleNames`, `Program.cs`, `index.html`, `app.css` und
`WebTest` ändern.

**Nicht dabei:** neue Werkzeuge, öffentliche Routen, große Dateien über 30 MB, Änderungen an der Desktop-App.

**Misslungen wäre es,** wenn sich an den bestehenden Seiten, Adressen oder eigenen Modulen etwas ändert, außer dass
die Navigation links steht.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Eintragen | Module und Seiten werden gefunden | Listen von Hand: Konflikt in jedem PR; leere Gerüste vorab: toter Code im Image |
| Navigation | Seitenleiste | Startseite mit Kacheln: ein Klick mehr, Snippets nicht mehr sofort da |
| Schwere Aufgaben | eine Sperre im Kern für alle Module | Sperre je Modul: zwei zugleich sprengen 768 MB; eigener Container: mehr Betrieb |
| Zuschnitt | zwei PRs, die kaum gemeinsame Dateien haben | ein PR: größer, und A müsste auf den Kern warten |

## F1: Webseite

- **Bereiche** stehen in einer Datei mit Adresse und Titel, die Webseite und Kern gemeinsam benutzen. Alle sechs
  sind von Anfang an eingetragen. Ein Bereich ohne Seite erscheint nicht in der Leiste.
- **Seiten** nennen Bereich, Reiter und Reihenfolge an sich selbst. Leiste und Reiter entstehen daraus. Hat ein Bereich nur
  eine Seite, gibt es keine Reiter.
- **Adressen:** `/`, `/dateien`, `/bilder` und `/tokens` bleiben. Weitere Werkzeuge liegen darunter, etwa `/bilder/groesse`.
  Der Kern liefert für bekannte Bereiche die Webseite aus. Ein unbekanntes Werkzeug darin zeigt „Nicht gefunden“ mit
  Status 200 statt 404; alles andere Unbekannte bleibt 404.
- **Zustand einer Seite** wie `ImageQueue`, der beim Abmelden zu leeren ist, trägt eine gemeinsame Schnittstelle. Anmelden
  der Dienste und Leeren beim Abmelden gehen damit von selbst, auch in den Tests.
- **Skripte und Stile** neuer Seiten liegen neben der Seite und werden erst mit ihr geladen. Bestehende bleiben, wo sie sind.
  Die Content Security Policy ändert sich nicht.
- **Anzeigename** eines Moduls ist die ID mit großem Anfangsbuchstaben. `ModuleNames` braucht dann keine Liste mehr.
- **Handy:** Die Leiste steckt hinter einem Menüknopf mit Beschriftung. Sie schließt nach der Auswahl und mit Escape, der
  Fokus geht dabei nicht verloren.

## F2: Kern

- **Module finden:** Testprojekt, `ModuleFolders` und Dockerfile nehmen alles unter `src/Modules/`. Die ID ist der
  Projektname ohne `Toolbox.` in Kleinbuchstaben. Auch der Image-Test prüft jedes Modul im Image.
- **Schwere Aufgaben:** `Toolbox.Abstractions` bekommt einen Dienst, der ein Programm des Moduls in einem eigenen Prozess
  ausführt. Er übernimmt das Verhalten aus `ImageConverter`: keine Geheimnisse in der Umgebung, eigener
  Ordner in `/tmp`, der danach verschwindet, Beenden bei Abbruch, Ablehnung mit Text, kein halbes Ergebnis als fertig.
- **Eine Aufgabe zugleich, über alle Module.** Warten und Rechnen dauern zusammen höchstens 90 Sekunden, weil Cloudflare
  nach 100 abbricht, das Warten allein höchstens 30. Wer nicht mehr drankommt, liest „Die Toolbox ist gerade beschäftigt“ (503). Heute zählt das
  Warten bei Bildern nicht mit.
- **`bilder` zieht um** und ist damit die Probe für den Dienst. Seine Tests bleiben inhaltlich gleich.
- **Eigene ältere Module** laufen ohne neuen Build weiter, der Vertrag wird nur ergänzt.
- Skript, Skill `/neues-modul` und `docs/modul-schreiben.md` passen zum neuen Stand.

## Was gemeinsam bleibt

`Toolbox.slnx`, `Directory.Packages.props`, README, `docs/oberflaeche.md` und bei Modulen mit Datenbank
`Toolbox.Client`. Das sind einzelne Zeilen oder Abschnitte. Das Skript trägt alphabetisch ein statt immer am Ende, damit
sich zwei PRs seltener treffen.

## Fertig, wenn

1. Ein Probemodul und eine Probeseite erscheinen, ohne dass außer `Toolbox.slnx` eine bestehende Datei geändert wurde. Beide
   werden danach wieder entfernt.
2. Zwei Module starten gleichzeitig eine schwere Aufgabe und laufen nacheinander.
3. Ganze Suite grün, `.github/image-testen.sh` bestanden, ein HEIC mit 48 Megapixeln im Container mit 768 MB.
4. Leiste und Seiten im Browser bei 1280 und 390 px geprüft, auch nur mit der Tastatur.

## Bleibt dem Bauen überlassen

Namen und genaue Form der Schnittstellen, wie die Seiten gefunden werden, der Aufbau der Schleife im Dockerfile.

## Vorher

Erledigt am 25.12.2026: Der Projektordner ist mit `Hemp0r/toolbox` verbunden, die fehlenden Dateien sind da.
