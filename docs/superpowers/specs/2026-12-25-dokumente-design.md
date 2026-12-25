# Paket C: Dokumente

Stand: 25.12.2026 · Status: freigegeben · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

PDFs ordnen, und sehen und entfernen, was ein Dokument über seinen Verfasser verrät. Neues Modul `dokumente`, gespeichert wird nichts.

**Nicht dabei:** Dokumente umwandeln (Markdown, HTML, DOCX, PDF), gescannte PDFs durch kleinere Bilder verkleinern, OCR, PDFs
bearbeiten, unterschreiben oder entsperren, Excel und PowerPoint.

**Misslungen wäre es,** wenn die Seite „entfernt“ sagt und der Name noch in der Datei steht.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| PDF | Programm `qpdf` (Apache 2.0) aus Ubuntu, rund 10 MB im Image, bekommt Sicherheitsupdates mit dem Image | PDFsharp: ab 6.5 unter AGPL, die MIT-Fassung 6.2 bekäme keine Updates mehr; PdfPig: schreibt nur einfache PDFs |
| DOCX | mit Bordmitteln von .NET, es ist ein ZIP mit XML | Open XML SDK: für drei kleine Dateien zu viel |

## C1: PDF, `/dokumente`

- PDFs auswählen, zusammen höchstens 30 MB und 50 Dateien. Die Reihenfolge in der Liste lässt sich mit der Maus und mit Knöpfen ändern.
- **Zusammenfügen:** alle in der Reihenfolge der Liste zu einem PDF.
- **Trennen**, ein PDF: jede Seite einzeln als ZIP, oder ein Bereich wie `1-3, 7` als ein PDF. Höchstens 500 Seiten einzeln.
- **Drehen**, ein PDF: alle Seiten oder ein Bereich, um 90° nach links, rechts oder 180°.
- **Komprimieren**, ein PDF: ohne sichtbaren Verlust. Die Seite nennt vorher und nachher. Wird es nicht kleiner, sagt sie das und bietet
  keine Datei an. Bei Scans spart es kaum etwas, auch das steht da.
- Geschützte PDFs lehnt die Toolbox ab, auch wenn sie sich ohne Passwort öffnen lassen und nur Bearbeiten oder Drucken gesperrt ist. Beim
  Zusammenfügen nennt sie die Datei. Leicht beschädigte repariert `qpdf`.
- Eine digitale Unterschrift wird durch jede Änderung ungültig, das steht auf der Seite.

## C2: Metadaten, `/dokumente/metadaten`

- Für PDF und DOCX: Titel, Autor, zuletzt geändert von, Firma, Programm, Daten, Stichwörter, dazu eigene Felder. Ohne alles steht das ausdrücklich da.
- **„Alle entfernen“** liefert eine bereinigte Datei, auch ohne Erstell- und Änderungsdatum. Die Toolbox liest sie vor dem Ausliefern noch
  einmal und lehnt ab, wenn etwas übrig ist.
- Was sie **nicht** entfernt, nennt sie mit Anzahl: Kommentare und nachverfolgte Änderungen in DOCX samt Namen, Anmerkungen und Anhänge in PDF.
  Hinweis dazu: Metadaten von Bildern im Dokument prüft sie nicht.

## Für beide

- Alles läuft über `IHeavyWork`: eigener Prozess, nacheinander, höchstens 90 Sekunden. `qpdf` startet darin mit festem Pfad und festen
  Argumenten, nie über eine Shell. Dateinamen des Nutzers gehen nie an die Toolbox.
- DOCX ist ein ZIP: Entpackt höchstens 200 MB und 10.000 Einträge. XML ohne DTD und ohne externe Verweise.
- `/tmp` hat nur 64 MB. Ergebnisse gehen deshalb direkt in die Antwort, einzelne Seiten nacheinander ins ZIP.
- Für KI-Agenten gibt es nur `dokumente_formats` mit Formaten und Grenzen. Dokumente gehen nicht durch das Modell.
- Nichts über Inhalt, Metadaten oder Bereiche ins Log. Nach dem Verlassen der Seite sind die Dateien weg.

## Fertig, wenn

1. Jede Funktion ist mit PDFs verschiedener Herkunft getestet: Word, Browser, Scan, beschädigt, geschützt, mit Formular.
2. Nach „Alle entfernen“ findet eine Suche in der entpackten Datei keinen der vorher gesetzten Werte.
3. Eine ZIP-Bombe und 30 MB PDF im Container mit 768 MB: Die Toolbox läuft weiter.
4. Seiten bei 1280 und 390 px und nur mit der Tastatur geprüft, ganze Suite grün.

## Umfang

Zwei PRs nacheinander in einer Session, gleichzeitig mit dem Bilder-Paket. Gemeinsame Stellen mit anderen Paketen sind einzelne Zeilen in
`Toolbox.slnx`, `Dockerfile` und `docs/oberflaeche.md`. Für die Tests muss `qpdf` installiert sein, am Mac mit `brew install qpdf`. Fehlt es, scheitern
die PDF-Tests mit genau diesem Hinweis.
