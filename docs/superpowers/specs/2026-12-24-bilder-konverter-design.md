# Bilder konvertieren

Stand: am 24.12.2026 freigegeben.

## Ziel

Ein oder mehrere Bilder auf der Webseite wählen, mit einem Klick auf „Start“ alle konvertieren und herunterladen.
Häufigster Fall: HEIC vom iPhone nach JPEG oder PNG.

Nicht dabei: Bilder verkleinern oder bearbeiten, eine Ablage, die Desktop-App, HEIC als Ausgabe.

Misslungen wäre es, wenn ein kaputtes Bild unbemerkt als „fertig“ gilt, eine Datei die übrigen aufhält oder ein
großes Foto die ganze Toolbox lahmlegt.

## Wege

| Weg | Dafür | Dagegen |
|---|---|---|
| **Server mit Magick.NET** (gewählt) | eine Bibliothek für alle Formate, überall gleich, testbar | Upload-Limit in nginx anheben, größeres Image |
| Browser mit libheif (WebAssembly) | Fotos bleiben auf dem Gerät | weitere JavaScript-Bibliothek, belastet den Speicher des Handys |

Gemessen mit Magick.NET-Q8-AnyCPU 15.1.2 auf macOS arm64 und im Container für `linux/amd64`:

- HEIC wird gelesen, nicht geschrieben.
- Ein HEIC mit 48 Megapixeln braucht bis zu 524 MB (cgroup-Spitze, ohne die Toolbox selbst).
- Drehung stimmt bei JPEG und HEIC. HEIC wird schon beim Lesen gedreht, die Angabe in EXIF muss danach auf 1 stehen.
- EXIF mit GPS, Datum und Kamera übersteht den Weg nach JPEG, PNG und WebP; `Strip` entfernt alles davon.
- Ein abgeschnittenes HEIC ergibt **ohne Fehler und ohne Warnung** ein teils grünes Bild, ein abgeschnittenes JPEG
  nur eine Warnung.
- Lizenz: Magick.NET Apache 2.0, libheif und libde265 LGPL. `Notice.txt` des Pakets kommt mit ins Image.

## Modul `bilder`

Ohne Datenbank, fest im Image.

`POST /api/bilder/convert?to=jpeg|png|webp&stripMetadata=false`: ein Bild als Body, die Antwort ist das fertige Bild.
Je Bild eine Anfrage, so betrifft ein Fehler nur dieses Bild. Es wird nichts dauerhaft gespeichert und kein Dateiname geloggt.

- **Eingabe:** HEIC/HEIF, JPEG, PNG, WebP, AVIF, TIFF, GIF, BMP. Entscheidend ist der Inhalt, nicht die Endung; nur
  diese Formate werden überhaupt an ImageMagick gegeben. Bei mehreren Bildern in einer Datei zählt das erste.
- **Ausgabe:** JPEG (Qualität 90, Transparenz wird weiß), PNG, WebP (Qualität 90).
- **Metadaten:** `stripMetadata` fehlt oder ist `false`: alles bleibt, auch der GPS-Ort. `true`: alles wird entfernt,
  auch das Aufnahmedatum. Das Farbprofil bleibt immer, sonst stimmen die Farben nicht.
- **Drehung:** wird ins Bild übernommen und in EXIF auf 1 gesetzt.
- **Grenzen:** 30 MB je Datei, 50 Megapixel, geprüft an den Kopfdaten vor dem Dekodieren.
- **Speicher:** Es läuft immer nur eine Umwandlung, weitere warten. ImageMagick bekommt feste Grenzen für Speicher.
- **Eigener Prozess je Bild:** nach Messungen im Container ergänzt. Im Prozess der Toolbox blieb nach großen Bildern
  Speicher belegt, und Docker beendete sie beim nächsten. Jetzt trifft das nur das eine Bild. Der Prozess kennt keine
  Geheimnisse der Toolbox, hat 90 Sekunden und einen eigenen Ordner in `/tmp`, der danach gelöscht wird.
- **Kaputte Dateien:** Bei HEIC und AVIF prüft das Modul, ob alle Blöcke der Datei vollständig da sind. Meldet
  ImageMagick beschädigte Bilddaten, auch nur als Warnung, wird abgelehnt.
- Ablehnungen sind `RejectedException` mit deutschem Text: leer, unbekanntes Format, zu groß, zu viele Pixel, beschädigt.

## KI-Agenten

`bilder_formats` (`Read`): Formate und Grenzen. Konvertieren bekommt bewusst kein Werkzeug: jedes Foto ginge als Text
durch das Modell und damit zum KI-Anbieter.

## Webseite

Neue Seite `/bilder`, in der Navigation „Bilder“ zwischen Snippets und Tokens; die Token-Seite kennt den Anzeigenamen.

- Bilder über Knopf oder Ziehen wählen, bis 50 je Durchgang. Vor dem Start einzeln entfernbar.
- Zielformat JPEG (vorgewählt), PNG oder WebP.
- Checkbox **„Metadaten entfernen?“**, ohne Haken vorgegeben. Darunter: „Ohne Haken bleiben Aufnahmedatum, Kamera und
  GPS-Ort in den Bildern.“
- „Start“ schickt ein Bild nach dem anderen. Jede Zeile zeigt wartet, wird konvertiert, Ergebnis mit Größe oder den
  Fehler. „Abbrechen“ hält an, Fertiges bleibt.
- Download einzeln oder „Alle als ZIP herunterladen“; das ZIP entsteht im Browser und enthält nur Gelungenes.
  Gleiche Namen bekommen eine Nummer: `IMG_1.jpg`, `IMG_1 (2).jpg`.
- Wer Format oder Checkbox nach einem Durchgang ändert, behält die Auswahl und klickt wieder „Start“.
- Ergebnisse liegen nur im offenen Tab. Keine Vorschaubilder. Die Content Security Policy bleibt, wie sie ist.
- Zu große Dateien lehnt schon die Seite ab. Antwortet nginx mit 413, nennt die Meldung das Limit des Proxys.

## Betrieb

`docs/authelia.md`: `client_max_body_size` von `8m` auf `32m`. Den laufenden Proxy stellt der Nutzer selbst um.

## Fertig, wenn

- Tests decken Formate, Drehung, Metadaten an und aus, Grenzen, abgeschnittene Dateien, Reihenfolge und die Seite ab.
- Ganze Suite grün, `.github/image-testen.sh` bestanden, dazu ein HEIC mit 48 Megapixeln im Container mit 768 MB.
- Seite im Browser bei 1280 und 390 px geprüft, Anleitungen aktuell.

## Bleibt dem Bauen überlassen

Aufteilung der Klassen, genaue Grenzwerte für ImageMagick, Aufbau des ZIP im Browser.
