# Bilder konvertieren: Bauplan

**Ziel:** Modul `bilder` und Seite `/bilder` nach dem [Entwurf](../specs/2026-12-24-bilder-konverter-design.md).

**Aufbau:** Das Modul wandelt je Anfrage ein Bild mit Magick.NET um. Auf der Seite hält `images.js` Dateien und
Ergebnisse als Blobs und lädt sie hoch; Ablauf und Meldungen stehen in C#. So geht kein Bild durch den Speicher von
WebAssembly.

**Grenzen:** 30 MB (30.000.000 Byte) je Datei, 50 Megapixel, 50 Bilder je Durchgang, eine Umwandlung zugleich.
Texte deutsch, Warnungen sind Fehler, die Content Security Policy bleibt unverändert.

## 1. Modul

Dateien: `src/Modules/Toolbox.Bilder/`, `tests/Toolbox.Tests/BilderTests.cs`, Testbilder in `tests/Toolbox.Tests/bilder/`.

- [ ] Tests: HEIC nach JPEG, PNG, WebP; Drehung aus HEIC, JPEG, PNG; Metadaten an und aus; Transparenz; CMYK;
      jede Ablehnung; ein Fehler hält das nächste Bild nicht auf; gleichzeitige Anfragen; Token; Werkzeug für Agenten.
- [ ] `ImageFormats.Detect(byte[])` erkennt am Inhalt, `ImageContent.IsComplete(byte[])` prüft HEIC/AVIF auf Vollständigkeit.
- [ ] `ImageConverter.ConvertAsync(Stream, long?, string?, bool, CancellationToken)` liefert das fertige Bild.
- [ ] `POST /convert`, Werkzeug `bilder_formats`.

## 2. Webseite

Dateien: `src/Toolbox.Web/{Images.cs,ModuleNames.cs}`, `Pages/Images.razor`, `wwwroot/images.js`, dazu Layout, Token-Seite,
`ModuleHint`, `Website.Pages`; Tests in `tests/Toolbox.Web.Tests/ImagesPageTests.cs`.

- [ ] Tests: Auswahl, Start der Reihe nach, Fehler mittendrin, Abbrechen, Format und Checkbox, zu groß, zu viele,
      ZIP-Namen, abgelaufene Sitzung, Modul nicht aktiv, Abmelden leert alles.
- [ ] Seite bauen, im Browser bei 1280 und 390 px prüfen, ZIP mit `unzip -t` prüfen.

## 3. Betrieb

- [ ] `Dockerfile` (nur die Bibliothek der Zielarchitektur, Lizenztexte), `image-testen.sh`, 48-Megapixel-HEIC bei 768 MB.
- [ ] `docs/authelia.md`, `docs/oberflaeche.md`, `docs/mcp.md`; ganze Suite.

## Worauf bei der Durchsicht zu achten ist

- RAW-Fotos (DNG) sehen aus wie TIFF und ergäben still nur ein Vorschaubild: ablehnen.
- Samsung hängt eigene Daten hinter das HEIC: trotzdem annehmen.
- Panoramen über 16.383 Pixel passen nicht in WebP: verständliche Meldung.
- Das XMP nennt die Drehung ein zweites Mal: ebenfalls auf 1 setzen, sonst drehen manche Programme doppelt.
- Läuft die Sitzung mitten im Durchgang ab, bleiben Auswahl und Fertiges stehen.
