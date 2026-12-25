# Paket B: Bilder

Stand: 25.12.2026 · Status: freigegeben · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

Fotos verkleinern, sehen, was in ihnen steckt, und Stellen unkenntlich machen, bevor man sie weitergibt. Alles im Modul
`bilder`, mit denselben Formaten und Grenzen wie heute: 30 MB und 50 Megapixel je Bild, gespeichert wird nichts.

**Nicht dabei:** automatisches Erkennen von Gesichtern oder Kennzeichen, freies Zuschneiden, Drehen, Metadaten ändern, mehrere Bilder
auf einmal verpixeln.

**Misslungen wäre es,** wenn sich eine verdeckte Stelle aus der fertigen Datei wiederherstellen lässt, auch aus der kleinen
Vorschau in den Metadaten.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Größe ändern | eigener Reiter wie im Mockup, mit eigenem Zielformat | Angabe auf „Konvertieren“: eine Seite weniger, aber mehr Auswahl auf einmal |
| Verdecken | auf dem Server am Original, der Browser zeigt nur eine Vorschau | nur im Browser: HEIC zeigt fast nur Safari, und große Fotos sprengen am iPhone die Zeichenfläche |
| Stellen finden | von Hand | automatisch: Modell im Image, und Übersehenes fiele nicht auf |

## B1: Größe, `/bilder/groesse`

- Bedienung wie „Konvertieren“: bis 50 Bilder, eine Liste, einzeln oder als ZIP herunterladen. Beide Seiten benutzen dieselben
  Bausteine, haben aber getrennte Listen. „Konvertieren“ selbst ändert sich nicht.
- Breite und Höhe in Pixel, dazu **Anpassen**: Einpassen (voreingestellt) oder Zuschneiden.
  - **Einpassen** behält das Seitenverhältnis, eine der beiden Angaben genügt.
  - **Zuschneiden** braucht beide, füllt sie aus und schneidet von der Mitte aus ab.
- Kleinere Bilder werden nie vergrößert. Beim Zuschneiden stimmt dann trotzdem das gewünschte Seitenverhältnis, nur mit
  weniger Pixeln.
- **Zielformat** „Wie bisher“ (voreingestellt), JPEG, PNG oder WebP. „Wie bisher“ heißt: JPEG, PNG und WebP bleiben, alles
  andere wird JPEG. Umwandeln und Verkleinern gehen so in einem Schritt, mit nur einmal Verlust. Auch den Haken „Metadaten
  entfernen?“ gibt es hier.
- Die Liste zeigt danach auch die neue Größe in Pixel.
- Ohne die neuen Angaben verhält sich `/api/bilder/convert` genau wie heute.

## B2: Metadaten, `/bilder/metadaten`

- Ein Bild auswählen, die Seite zeigt: Aufnahmedatum, Kamera und Objektiv, Belichtung, GPS-Ort, Software, Urheber,
  Beschreibung. Darunter aufklappbar alles Übrige mit technischem Namen.
- Ein **GPS-Ort** steht hervorgehoben oben, mit Koordinaten zum Kopieren. Kein Link zu einem Kartendienst, der bekäme den Ort.
- Enthält das Bild nichts, steht das ausdrücklich da.
- **„Ohne Metadaten herunterladen“** nutzt den vorhandenen Weg mit „Wie bisher“ als Format. Das Bild wird dabei neu
  gespeichert, das steht dabei.
- Gelesen wird im eigenen Prozess, ohne die Pixel zu öffnen. Sehr lange Werte werden gekürzt angezeigt.

## B3: Verpixeln, `/bilder/verpixeln`

- Ein Bild auswählen, die Vorschau erscheint, höchstens 1600 Pixel lang. Rechtecke zieht man mit Maus oder Finger, danach lassen sie
  sich verschieben, in der Größe ändern und löschen. Höchstens 100.
- **Mit der Tastatur:** „Stelle hinzufügen“ setzt ein Rechteck in die Mitte, Pfeiltasten verschieben es, mit Umschalttaste
  ändern sie die Größe, Entf löscht.
- **Schwärzen** (voreingestellt) füllt die Stelle deckend. **Verpixeln** macht grobe Blöcke, höchstens acht entlang der kürzeren
  Seite. Daneben steht: „Text und Nummern lieber schwärzen, verpixelt lassen sie sich manchmal erraten.“
- Der Server bearbeitet das Original in voller Größe und rundet jede Stelle nach außen. Metadaten samt Vorschaubild sind im
  Ergebnis immer weg, nur das Farbprofil bleibt.
- Format des Ergebnisses „Wie bisher“, der Dateiname bekommt `-verpixelt` oder `-geschwaerzt`.
- Ohne eine Stelle gibt es keinen Download.
- Während das Original bearbeitet wird, bleibt die Auswahl stehen, auch nach einem Fehler.

## Für alle drei

- Jede Bearbeitung läuft über `IHeavyWork`, also nacheinander und höchstens 90 Sekunden.
- Das Bild ist der Body der Anfrage. In der Adresse stehen nur Zahlen und Auswahl, nie der Dateiname.
- Die Listen von „Konvertieren“ und „Größe“ überstehen einen Seitenwechsel und werden beim Abmelden geleert. Bei „Metadaten“ und
  „Verpixeln“ ist das Bild nach dem Verlassen der Seite weg.
- `bilder_formats` nennt KI-Agenten auch die neuen Möglichkeiten. Ein Werkzeug zum Bearbeiten gibt es weiter nicht, die
  Bilder gingen sonst an den KI-Anbieter.
- Die Content Security Policy bleibt, wie sie ist. `blob:`-Bilder erlaubt sie nicht, die Vorschau muss anders auf die Seite.

## Fertig, wenn

1. **Größe:** Einpassen, Zuschneiden, nie vergrößern und gedrehte Handyfotos sind getestet.
2. **Metadaten:** Fotos mit und ohne GPS in JPEG und HEIC zeigen das Richtige, eine kaputte Datei eine verständliche Meldung.
3. **Verpixeln:** Ein Test liest das Ergebnis Pixel für Pixel: innen ist nichts vom Original, außen stimmt es. Auch bei
   gedrehten Fotos liegt die Stelle richtig, und Vorschaubild und Metadaten sind weg.
4. Alle drei mit einem HEIC von 48 Megapixeln im Container mit 768 MB.
5. Seiten bei 1280 und 390 px, mit Finger-Bedienung und nur mit der Tastatur geprüft, ganze Suite grün.

## Umfang

Drei PRs nacheinander in einer Session, in der Reihenfolge B1, B2, B3, weil sie denselben Code ändern. B2 und B3 brauchen „Wie
bisher“ und das Verkleinern aus B1. Start, sobald F2 gemergt ist.
