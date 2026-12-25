# Paket C: Dokumente

Stand: 25.12.2026 · Status: wartet auf Freigabe · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

PDFs ordnen, Texte zwischen Markdown, HTML und DOCX umwandeln, und sehen und entfernen, was ein Dokument über seinen Verfasser verrät.
Neues Modul `dokumente`, gespeichert wird nichts.

**Nicht dabei:** PDF als Ziel oder Quelle beim Umwandeln, OCR, PDFs bearbeiten, unterschreiben oder entsperren, Excel und PowerPoint.

**Misslungen wäre es,** wenn ein Dokument die Toolbox dazu bringt, Adressen im Heimnetz abzurufen, oder wenn die Seite „entfernt“
sagt und der Name noch in der Datei steht.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| PDF | Programm `qpdf` (Apache 2.0) aus Ubuntu, rund 10 MB im Image, bekommt Sicherheitsupdates mit dem Image | PDFsharp: ab 6.5 unter AGPL, die MIT-Fassung 6.2 bekäme keine Updates mehr; PdfPig: liest gut, schreibt nur einfache PDFs |
| Umwandeln | über HTML: Markdig, ReverseMarkdown, Mammoth, HtmlToOpenXml (alle MIT oder BSD) | Pandoc: GPL und groß im Image; LibreOffice: mehrere Hundert MB |
| PDF als Ziel | entfällt | von Markdown und HTML aus bräuchte es dieselbe Technik wie von DOCX; HTML druckt der Browser als PDF |

## C1: PDF, `/dokumente`

- PDFs auswählen, zusammen höchstens 30 MB und 50 Dateien. Die Reihenfolge in der Liste lässt sich mit der Maus und mit Knöpfen ändern.
- **Zusammenfügen:** alle in der Reihenfolge der Liste zu einem PDF.
- **Trennen**, ein PDF: jede Seite einzeln als ZIP, oder ein Bereich wie `1-3, 7` als ein PDF. Höchstens 500 Seiten einzeln.
- **Drehen**, ein PDF: alle Seiten oder ein Bereich, um 90° nach links, rechts oder 180°.
- **Komprimieren**, ein PDF: ohne sichtbaren Verlust. Die Seite nennt vorher und nachher. Wird es nicht kleiner, sagt sie das und bietet
  keine Datei an.
- PDFs mit Passwort werden mit klarer Meldung abgelehnt, beim Zusammenfügen mit dem Namen der Datei. Leicht beschädigte repariert
  `qpdf`, der Nutzer erfährt davon. Eine digitale Unterschrift wird durch jede Änderung ungültig, das steht dabei.

## C2: Umwandeln, `/dokumente/umwandeln`

| Von | Nach |
|---|---|
| Markdown | HTML, DOCX |
| HTML | Markdown, DOCX |
| DOCX | HTML, Markdown |

- Ein Dokument, höchstens 30 MB. Überschriften, Absätze, Listen, Tabellen, Links, Fett und Kursiv bleiben erhalten; Schriften, Farben und
  Seitenaufbau nicht. Das steht auf der Seite.
- Bilder aus DOCX sind im HTML enthalten. Im Markdown steht an ihrer Stelle nur ihr Beschreibungstext.
- **Nichts wird nachgeladen:** Bilder und Dateien, auf die ein Dokument verweist, holt die Toolbox nie, weder aus dem Netz noch von der Platte.
- Das Ergebnis wird nur heruntergeladen, nie in der Seite angezeigt: Fremdes HTML könnte Skripte enthalten.

## C3: Metadaten, `/dokumente/metadaten`

- Für PDF und DOCX: Titel, Autor, zuletzt geändert von, Firma, Programm, Daten, Stichwörter, dazu eigene Felder. Ohne alles steht das ausdrücklich da.
- **„Alle entfernen“** liefert eine bereinigte Datei. Die Toolbox liest sie vor dem Ausliefern noch einmal und lehnt ab, wenn etwas übrig ist.
- Was sie **nicht** entfernt, nennt sie mit Anzahl: Kommentare und nachverfolgte Änderungen in DOCX samt Namen, Anmerkungen und Anhänge in PDF.
  Hinweis dazu: Metadaten von Bildern im Dokument prüft sie nicht.

## C4: Gescannte PDFs kleiner machen

- Bei „Komprimieren“ kommt die Wahl **„Kleiner, Bilder in geringerer Auflösung“** dazu, etwa 150 dpi bei A4. Scans bestehen fast nur aus
  JPEG-Bildern, und an denen spart die verlustfreie Stufe kaum etwas.
- Nur gewöhnliche Farb- und Graubilder, alles Ungewöhnliche bleibt, wie es ist. Braucht Magick.NET auch in diesem Modul, rund 35 MB im Image.
- Eigener PR am Schluss. Zuerst ein kurzer Versuch mit echten Scans; lohnt es sich nicht, entfällt er.

## Für alle

- Alles läuft über `IHeavyWork`: eigener Prozess, nacheinander, höchstens 90 Sekunden. `qpdf` startet darin mit festem Pfad und festen
  Argumenten, nie über eine Shell. Dateinamen des Nutzers gehen nie an die Toolbox, die Meldungen ordnet die Seite zu.
- DOCX ist ein ZIP: Entpackt höchstens 200 MB und 10.000 Einträge. XML ohne DTD und ohne externe Verweise.
- `/tmp` hat nur 64 MB. Ergebnisse gehen deshalb direkt in die Antwort, einzelne Seiten nacheinander ins ZIP.
- Für KI-Agenten gibt es nur `dokumente_formats` mit Formaten und Grenzen. Dokumente gehen nicht durch das Modell.
- Nichts über Inhalt, Metadaten oder Bereiche ins Log.

## Fertig, wenn

1. Jede Funktion ist mit PDFs verschiedener Herkunft getestet: Word, Browser, Scan, beschädigt, mit Passwort, mit Formular.
2. Ein Test mit einem Lauscher auf `localhost` belegt, dass kein Dokument ihn erreicht, in allen sechs Richtungen und auch mit `file:`.
3. Nach „Alle entfernen“ findet eine Suche in der entpackten Datei keinen der vorher gesetzten Werte.
4. Eine ZIP-Bombe und 30 MB PDF im Container mit 768 MB: Die Toolbox läuft weiter.
5. Seiten bei 1280 und 390 px und nur mit der Tastatur geprüft, ganze Suite grün.

## Umfang

Vier PRs nacheinander in einer Session. Start, sobald F2 gemergt ist, gleichzeitig mit dem Bilder-Paket. Gemeinsame Stellen mit anderen
Paketen sind einzelne Zeilen in `Toolbox.slnx`, `Directory.Packages.props` und `docs/oberflaeche.md`. Dazu `Dockerfile`, CI und Anleitung: Für die
Tests muss `qpdf` installiert sein, am Mac mit `brew install qpdf`. Fehlt es, scheitern die PDF-Tests mit genau diesem Hinweis.
