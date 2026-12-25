# Paket C, Dokumente: Bauplan

> **Für Agenten:** Mit superpowers:subagent-driven-development oder superpowers:executing-plans Aufgabe für Aufgabe
> umsetzen. Schritte sind abhakbar.

**Ziel:** PDFs zusammenfügen, trennen, drehen und komprimieren; Metadaten von PDF und DOCX zeigen und entfernen.

**Aufbau:** Zwei PRs nacheinander: C1 PDF, C2 Metadaten. Neues Modul `dokumente` ohne Datenbank. Gerechnet wird in seinem Programm
über `IHeavyWork`, das dort `qpdf` startet; das erste Argument sagt, was zu tun ist. Dateien bleiben im Browser im Skript.

**Technik:** `qpdf` 12 aus Ubuntu, `System.IO.Compression`, Blazor WebAssembly auf .NET 11, bUnit, xUnit v3. Keine neuen NuGet-Pakete.

**Entwurf:** [Dokumente](../specs/2026-12-25-dokumente-design.md) · **Modul anlegen:** Skill `/neues-modul` · **Schwere Aufgaben und
Seiten:** `docs/modul-schreiben.md` · **Mockup:** [Variante A](https://claude.ai/artifact/JeuoavzgPje1jghoMbRr5D)

**Start:** F2 ist in `main`. C2 beginnt nach dem Merge von C1.

## Grenzen

- Texte deutsch, Warnungen sind Fehler, die Content Security Policy bleibt unverändert.
- 30 MB je Anfrage, nur `IHeavyWork`, kein eigener Prozess am Kern vorbei und keine eigene Sperre.
- `qpdf` nur mit festem Pfad (`/usr/bin`, `/opt/homebrew/bin`, `/usr/local/bin`), `ArgumentList` und selbst gebildeten Dateinamen. Eingaben des
  Nutzers werden vorher zu Zahlen und nie als Text weitergereicht.
- Namen, Inhalte, Metadaten und Bereiche nie an die Toolbox oder ins Log, soweit die Funktion sie nicht braucht. `qpdf` nennt in Fehlern Inhalte:
  Seine Ausgabe nicht weitergeben.
- Nicht anfassen: `src/Modules/Toolbox.Bilder`, `ImageQueue.cs`, `wwwroot/images.js`, `Pages/Images.razor`. Daran arbeitet Paket B gleichzeitig.
- Testklassen, die eine schwere Aufgabe starten, tragen `[Collection("Schwere Aufgaben")]`.

## Worauf beim Prüfen achten

1. Scheitert `qpdf` mitten in der Ausgabe, kommt nie ein halbes PDF als fertig an (Aufgabe 1).
2. PDF, das sich ohne Passwort öffnet, aber Bearbeiten sperrt: Es wird abgelehnt und nicht nebenbei entsperrt (Aufgabe 1).
3. Bereiche wie `3-1`, `0`, `1-`, `99999999999`, `1,,2` und leer: verständliche Meldung, kein Absturz (Aufgabe 1).
4. Der Name steht zusätzlich im XMP des PDFs oder in `custom.xml`: Nach dem Entfernen ist er auch dort weg (Aufgabe 3).
5. ZIP, das beim Entpacken riesig wird, auch wenn sein Verzeichnis kleine Größen behauptet (Aufgabe 3).

---

## C1, Aufgabe 1: Modul und PDF-Funktionen

**Dateien:** neu `src/Modules/Toolbox.Dokumente/` (`DokumenteModule.cs`, `Worker.cs`, `Qpdf.cs`, `PageRange.cs`), Test
`tests/Toolbox.Tests/DokumentePdfTests.cs`; ändern `Toolbox.slnx`, `Dockerfile`, `.github/workflows/toolbox.yml`, `.github/image-testen.sh`

**Liefert:** Body ist das PDF, bei `merge` alle hintereinander.

| Route unter `/api/dokumente` | Antwort |
|---|---|
| `POST /pdf/merge?sizes=180000-240000` | PDF |
| `POST /pdf/pages?pages=1-3,7` | PDF |
| `POST /pdf/split` | ZIP mit `seite-001.pdf` … |
| `POST /pdf/rotate?angle=90\|180\|270&pages=` | PDF, ohne `pages` alle Seiten |
| `POST /pdf/compress` | PDF |

- [x] Vorbereiten: `qpdf` lokal (`brew install qpdf`, vom Nutzer freigegeben), in der CI bei den Tests und im Image mit
      `apt-get install --no-install-recommends`. Fehlt es, scheitern die Tests mit „qpdf fehlt. Am Mac: brew install qpdf“.
- [x] Tests, Ergebnisse mit `qpdf` nachgezählt:
  - Zwei PDFs mit 2 und 3 Seiten ergeben 5 in der richtigen Reihenfolge (Seitengrößen verschieden). `sizes` passt nicht zum Body, eins, 51 oder mehr
    Dateien: 400.
  - `pages=1-3,7` ergibt 4 Seiten, `pages=7,1` in dieser Reihenfolge. `split` ergibt je Seite ein gültiges PDF; über 500 Seiten: „Mehr als 500 Seiten
    lassen sich nicht einzeln trennen.“
  - `rotate` addiert zur vorhandenen Drehung und trifft nur die genannten Seiten.
  - `compress` wird bei einem unkomprimierten PDF kleiner, alle Seiten bleiben.
  - Ungültiger Bereich: „Der Bereich ist ungültig. Beispiel: 1-3, 7“. Über das Ende hinaus: „Das PDF hat nur 5 Seiten.“
  - Geschützt, mit und ohne nötiges Passwort: „Das PDF ist geschützt.“, bei `merge` „Das 2. PDF ist geschützt.“
  - Kein PDF (415), leer, unrettbar, über 30 MB (413). Leicht beschädigtes (kaputte Querverweise) gelingt. Formularfelder bleiben beim Zusammenfügen.
  - Ohne Anmeldung 401. `dokumente_formats` nennt Formate und Grenzen.
- [x] Umsetzen: Eingaben als Dateien nach `Path.GetTempPath()`, Ergebnis von `qpdf` über die Standardausgabe direkt weiterreichen. Endet es nicht mit 0, eine
      Ausnahme werfen. Alles, was sich vorher prüfen lässt (Schutz, Seitenzahl, Bereich), vor dem ersten Byte prüfen.
      `--warning-exit-0 --no-warn` für reparierte; Komprimieren mit `--object-streams=generate --recompress-flate --compression-level=9`. Ohne
      `--optimize-images`: Das halbiert die Farbauflösung von Bildern bei jeder Qualität, an dünner farbiger Schrift sieht man es.
- [x] `split` Seite für Seite, damit `/tmp` reicht. Mit 500 Seiten und 30 MB im Container messen; über 60 Sekunden mehrere Seiten je Aufruf erzeugen.
- [x] `image-testen.sh`: `POST /api/dokumente/pdf/merge` ohne Anmeldung 401, und `qpdf --version` läuft im Container.
- [x] Commit: `feat: PDFs zusammenfügen, trennen, drehen und komprimieren`.

## C1, Aufgabe 2: Seite „PDF“

**Dateien:** neu `src/Toolbox.Web/Pages/Pdf.razor`, `.razor.css`, `.razor.js`; ändern `docs/oberflaeche.md`; Test
`tests/Toolbox.Web.Tests/PdfPageTests.cs`

**Benutzt:** `toolbox.pick`. `/dokumente`, `[ToolPage("dokumente", "PDF")]`, Hinweis bei inaktivem Modul wie auf „Bilder“.

- [x] Tests:
  - Zusammenfügen ist voreingestellt. Reihenfolge ändern mit „Nach oben“ und „Nach unten“, der Fokus wandert mit, Ansage „rechnung.pdf ist jetzt 2 von 3“.
  - Zu wenige oder zu viele PDFs für die gewählte Aufgabe: Es steht da, was fehlt, gesendet wird nichts. Grenzen von 30 MB und 50 Dateien vor dem Senden.
  - Je Aufgabe genau die Adresse aus Aufgabe 1. Eingaben wie ` 1 - 3 ; 7 ` werden zu `1-3,7`.
  - Namen der Ergebnisse: `zusammengefuegt.pdf`, sonst `<name>-seiten.pdf`, `<name>-seiten.zip`, `<name>-gedreht.pdf`, `<name>-komprimiert.pdf`.
  - Komprimieren: „3,2 MB → 2,1 MB“ und Herunterladen, oder „Das PDF ist schon so klein wie möglich.“ ohne Knopf. Daneben: „Bei Scans spart das kaum etwas.“
  - „Das 2. PDF ist geschützt.“ erscheint mit dem Dateinamen. Fehler lassen die Liste stehen, Abbrechen auch. 401 wie bei „Bilder“.
- [x] Ziehen mit der Maus zusätzlich zu den Knöpfen, im Skript. Hinweis zur digitalen Unterschrift aus dem Entwurf.
- [x] Commit: `feat: Seite für PDFs`. Dann „Abschluss je PR“.

---

## C2, Aufgabe 3: Metadaten lesen und entfernen

**Dateien:** neu `PdfMetadata.cs`, `DocxMetadata.cs` im Modul; ändern `DokumenteModule.cs`, `Worker.cs`; Test
`tests/Toolbox.Tests/DokumenteMetadataTests.cs`

**Liefert:** `POST /metadata` mit JSON und `POST /metadata/remove?type=pdf|docx` mit der bereinigten Datei.

```csharp
internal sealed record DocumentMetadata(string Type, IReadOnlyList<MetadataValue> Values, IReadOnlyList<Remaining> Remaining);
internal sealed record MetadataValue(string Name, string Value);   // Name wie im Dokument, z. B. "Author"
internal sealed record Remaining(string Kind, int Count);          // comments, changes, annotations, attachments
```

- [ ] Tests:
  - PDF: Info-Verzeichnis samt eigener Felder und XMP. DOCX: `core.xml`, `app.xml`, `custom.xml`.
  - Nach dem Entfernen liefert `/metadata` keine Werte, und keiner der gesetzten Texte steht in der entpackten Datei. Auch Erstell- und Änderungsdatum
    und `docProps/thumbnail` sind weg. Alles andere ist gleich: jeder übrige Teil des DOCX Byte für Byte, Seitenzahl und Formular beim PDF.
  - Gezählt werden Kommentare und Änderungen auch in Kopf- und Fußzeilen; beim PDF Anmerkungen ohne Links und Formularfelder.
  - Bleibt etwas übrig: 500 mit „Die Metadaten ließen sich nicht vollständig entfernen.“ Die Prüfung mit einem Test erzwingen.
  - `type` passt nicht zum Inhalt, `.docm`, `.xlsx`, ein beliebiges ZIP: 415. Geschütztes DOCX: „Das Dokument ist geschützt.“
  - Über 200 MB entpackt oder 10.000 Einträge: „Das Dokument ist entpackt zu groß.“ Gezählt werden die wirklich gelesenen Bytes.
  - DTD und externe Verweise im XML werden nicht aufgelöst. Werte über 500 Zeichen gekürzt, höchstens 300.
- [ ] PDF: `--remove-info` lässt das Änderungsdatum absichtlich stehen. Geprüft am 25.12.2026 mit qpdf 12.3.2: Das Info-Objekt mit
      `--update-from-json` durch `{}` ersetzen und dazu `--remove-metadata` entfernt alles. XMP an einzelnen Seiten und Bildern mit bedenken.
- [ ] Commit: `feat: Metadaten von Dokumenten lesen und entfernen`.

## C2, Aufgabe 4: Seite „Metadaten“

**Dateien:** neu `src/Toolbox.Web/Pages/DocumentMetadata.razor`, `.razor.css`, `.razor.js`; ändern `docs/oberflaeche.md`; Test
`tests/Toolbox.Web.Tests/DocumentMetadataPageTests.cs`

**Benutzt:** `/dokumente/metadaten`, `[ToolPage("dokumente", "Metadaten", 1)]`.

- [ ] Tests: bekannte Felder mit deutschem Namen, Datum lesbar, eigene Felder darunter; ohne alles „Dieses Dokument enthält keine Metadaten.“; „Alle entfernen“ lädt
      unter dem alten Namen mit `-bereinigt` herunter; Übriges steht als „Nicht entfernt: 3 Kommentare, 1 Änderung. Darin können Namen stehen.“;
      ein neues Dokument ersetzt das alte, auch wenn dessen Antwort später kommt.
- [ ] Hinweis: „Metadaten von Bildern im Dokument prüft die Toolbox nicht.“
- [ ] Commit: `feat: Seite für Dokument-Metadaten`. Dann „Abschluss je PR“.

---

## Abschluss je PR

C1: am 25.12.2026 alles erledigt. Offen für C2.

- [ ] Ganze Suite grün, die drei Testprojekte nach einem gemeinsamen Build gleichzeitig mit `--no-build`.
- [ ] Image bauen, `image-testen.sh`, Zuwachs der Größe nennen. Im Container mit 768 MB: 30 MB PDF durch jede Funktion, bei C2 auch die ZIP-Bombe. Die
      Toolbox läuft danach weiter, `/tmp` ist leer.
- [ ] Ergebnisse in einem anderen Programm öffnen. PDFs verschiedener Herkunft, soweit ohne fremde private Dateien beschaffbar.
- [ ] Veröffentlichte Fassung im Browser bei 1280 und 390 px und nur mit der Tastatur.
- [ ] README und `docs/oberflaeche.md` nennen das Neue in wenigen Zeilen.
- [ ] Unabhängiger Review des ganzen Branches, Befunde beheben, PR öffnen. Nicht mergen.
