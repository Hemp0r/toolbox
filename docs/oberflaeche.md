# Webseite und Desktop-App benutzen

Die **Webseite** ist die Adresse der Toolbox, zum Beispiel `https://toolbox.example.com`. Dort
liegen Snippets, Dateien und Tokens, dort lassen sich Bilder konvertieren, verkleinern, verpixeln und auf Metadaten
prüfen, PDFs ordnen und Metadaten aus Dokumenten entfernen, und es ist nichts einzurichten.
Die **Desktop-App** sitzt in der
Menüleiste und sendet die Zwischenablage oder holt Snippets, auch per Tastenkombination.

Die Module der Webseite stehen links, Snippets zuerst, die übrigen nach Namen. Tokens und „Abmelden“ stehen unten in
derselben Leiste. In schmalen Fenstern und am Handy öffnet sie der Knopf „Menü“ oben rechts. Hat ein Modul mehrere Werkzeuge,
stehen sie als Reiter über der Seite. Fehlt eines, ist es abgeschaltet oder für dich nicht freigegeben. Die Startseite führt
gleich zum obersten Eintrag.

**Sprache:** Webseite und Desktop-App gibt es auf Englisch und Deutsch. Es gilt die erste der beiden aus der Sprachliste des
Browsers oder des Systems, sonst Englisch. Einen Schalter in der Toolbox gibt es nicht. Diese Anleitungen nennen die deutschen Namen.

## Seiten von Modulen

Die Seite eines Moduls stammt von seinem Autor. Sie läuft abgeschottet und erreicht nur ihr eigenes Modul, nicht deine Anmeldung und nicht den Rest der
Toolbox.

- Möchte ein Modul eine andere Seite öffnen, zeigt die Toolbox vorher die ganze Adresse. Erst „Öffnen“ führt dorthin.
- „Dieses Modul wurde aktualisiert“ erscheint, wenn inzwischen eine neue Version da ist. „Neu laden“ holt sie; speichere
  vorher, was offen ist.
- Knöpfe über der Seite, durch eine Linie getrennt, gehören zum Modul.
- Gib auf der Seite eines Moduls nie dein Passwort ein. Die Toolbox fragt dort nie danach.

## Module verwalten

Unten in der Leiste unter „Module“, nur für Admins. Wie man Admin wird, steht in
[authelia.md](authelia.md#admins-und-gruppen).

- **Abschalten:** Danach ist ein Modul für alle weg, auf der Webseite, an der API und für KI-Agenten. Daten, Freigaben und
  Tokens bleiben und gelten nach dem Einschalten wieder. Aufgeräumt wird solange nicht, abgelaufene Dateien bleiben also
  liegen.
- **Zugriff:** „Alle“ oder ausgewählte Gruppen und Nutzer. Das gilt auch für vorhandene Tokens und verbundene Agenten, ab
  der nächsten Anfrage. Es gilt auch für dich: Admins brauchen den Zugriff wie jeder andere.
- Zur Auswahl steht, wer sich schon einmal angemeldet hat. Gruppen lassen sich auch vorher eintippen, genau so geschrieben
  wie in Authelia.
- **Rollen:** Manche Module unterscheiden, wer darin was darf. Wer welche Rolle hat, steht unter „Rechte“. Zugriff auf das
  Modul gibt eine Rolle nicht.
- **Installieren, aktualisieren, entfernen:** geht mit allen Modulen, auch mit denen, die mit der Toolbox kamen. Vorher steht da, was ein
  Paket will. Den Fortschritt zeigt die Seite oben; sie darf man dabei schließen. Scheitert ein Update, läuft die alte Version
  mit ihren Daten weiter, und der Grund steht da.
- **Weitere Module** zeigt, was es in den Quellen noch gibt, und woher es kommt. „Ansehen“ lädt das Paket und zeigt, was es will. Installiert
  wird erst, wenn du danach zustimmst.
- **Updates:** Die Zahl neben „Module“ in der Leiste sagt, wie viele Module eine neuere Version haben. Die Toolbox fragt einmal
  am Tag, „Nach Updates suchen“ bei den Quellen fragt sofort.
- **Quellen:** Neben dem Katalog der Toolbox kannst du Git-Repositories eintragen, wenn der Betreiber das
  [erlaubt hat](authelia.md#module-aus-fremden-repositories). Nimm die Adresse aus dem Browser, zum Beispiel
  `https://github.com/berta/toolbox-wetter`, mit `#dev` am Ende auch einen anderen Branch als den üblichen. Eingetragen wird sie erst,
  wenn sich dort eine `toolbox.json` lesen lässt. Entfernst du sie, laufen Module von dort weiter, bekommen aber keine Updates mehr; auf ihrer
  Karte steht dann „ohne Updates“. Neu eintragen bringt die Updates zurück.
- **Herkunft:** „Community“ heißt, dass den Code niemand von der Toolbox geprüft hat. Lies vor dem Installieren die Adresse, sie
  steht immer ganz da. Ein Modul wechselt seine Quelle nie von selbst: Dafür entfernst du es und installierst es aus der anderen.
- **Übernahme:** Liegen von einem entfernten Modul noch Daten da und das neue mit derselben ID kommt von jemand anderem, steht das vor
  dem Installieren dabei. Willst du ihm die Daten nicht geben, lösche sie vorher unter „Reste entfernter Module“.
- **Entfernen** lässt Daten, Sicherungen und Rechte für eine spätere Installation liegen, außer mit dem Haken „Auch alle Daten
  löschen“. Was liegen blieb, steht unter „Reste entfernter Module“.
- **Ausgabe** zeigt die letzten 50 Zeilen, die ein Modul seit dem Start der Toolbox ausgegeben hat.

Was der Betreiber dafür einstellt, steht in [authelia.md](authelia.md#module-installieren).

## Bilder konvertieren

Auf der Webseite unter „Bilder“: Fotos auswählen oder hineinziehen, Zielformat wählen, „Start“. Fertige Bilder
gibt es einzeln oder zusammen als ZIP. Kaputte Dateien nennt die Seite, die übrigen macht sie trotzdem fertig.

- **Eingabe:** HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF und BMP. Bei mehreren Bildern in einer Datei zählt das erste.
- **Ausgabe:** JPEG, PNG oder WebP. In JPEG wird Durchsichtiges weiß.
- **Grenzen:** 30 MB und 50 Megapixel je Bild, 50 Bilder je Durchgang, WebP höchstens 16.383 Pixel je Seite.
- **Metadaten:** Aufnahmedatum, Kamera und GPS-Ort bleiben erhalten, auch der Ort beim Weitergeben. Der Haken
  „Metadaten entfernen?“ löscht sie. Bei TIFF gehen sie immer verloren.
- **Dauer:** Die Toolbox wandelt ein Bild nach dem anderen um. Ein Foto mit 48 Megapixeln braucht einige Sekunden,
  nach WebP deutlich länger.
- Die Toolbox speichert keine Bilder. Andere Seiten der Toolbox sind in Ordnung, bis alles heruntergeladen ist. Wer neu lädt
  oder sich abmeldet, verliert auch die Ergebnisse.
- Meldet die Seite schon bei kleineren Dateien „zu groß“, fehlt `client_max_body_size 32m` im nginx, siehe
  [authelia.md](authelia.md).

## Bilder verkleinern

Unter „Bilder“, Reiter „Größe“. Bedienung, Formate und Grenzen wie beim Konvertieren, aber mit einer eigenen Liste.

- **Einpassen** behält das ganze Bild, eine der beiden Angaben genügt. **Zuschneiden** braucht Breite und Höhe, füllt beides
  aus und schneidet von der Mitte aus ab.
- Vergrößert wird nie. Beim Zuschneiden stimmt trotzdem das Seitenverhältnis, nur mit weniger Pixeln.
- **Zielformat:** „Wie bisher“ lässt JPEG, PNG und WebP, wie sie sind, alles andere wird JPEG.
- Die Grenze von WebP gilt für das verkleinerte Bild.
- Für Skripte: `POST /api/bilder/convert?to=jpeg&width=1920&height=1080&fit=inside`, das Bild als Body. `fit=cover`
  schneidet zu.

## Stellen in Bildern unkenntlich machen

Unter „Bilder“, Reiter „Verpixeln“: ein Bild auswählen, mit Maus oder Finger Rechtecke über die Stellen ziehen, dann
„Herunterladen“. Höchstens 100 Stellen. Formate und Grenzen wie beim Konvertieren.

- **Schwärzen** ist voreingestellt und für Text und Nummern die richtige Wahl. **Verpixelt** lassen sie sich manchmal
  erraten. Stellen, die sich fast oder ganz berühren, werden zusammen verpixelt, damit die Blöcke grob bleiben.
- Gerechnet wird am Original in voller Größe. Unter den Stellen bleibt nichts davon übrig, und Metadaten samt
  Vorschaubildern sind in der neuen Datei immer weg. Das Original auf dem Gerät ändert sich nicht.
- **Tastatur:** „Stelle hinzufügen“ setzt ein Rechteck in die Mitte. Pfeile verschieben es, mit Umschalttaste ändern sie
  die Größe, Entf löscht.
- JPEG, PNG und WebP bleiben, alles andere wird JPEG. Von Animationen bleibt nur das erste Bild.
- Für Skripte: `POST /api/bilder/redact?to=jpeg&mode=black&areas=x-y-w-h_x-y-w-h`, das Bild als Body, `mode=pixelate`
  verpixelt. Die Zahlen sind Hunderttausendstel von Breite und Höhe des aufrechten Bildes.

## Metadaten von Bildern

Unter „Bilder“, Reiter „Metadaten“: ein Bild auswählen oder hineinziehen. Die Seite zeigt GPS-Ort, Aufnahmedatum, Kamera,
Objektiv, Belichtung, Software, Urheber und Beschreibung, darunter aufklappbar alles Übrige mit technischem Namen.

- Gelesen werden EXIF, XMP, IPTC, Kommentare und Text in PNG. Formate und Grenzen wie beim Konvertieren. Was hinter dem
  Bild hängt, etwa das Video eines Bewegtfotos, nennt die Seite nur mit Größe, weitere Seiten eines TIFF und Vorschau-
  oder Zusatzbilder in HEIC (`HEIC:thmb`, `HEIC:auxl`) nur mit Anzahl.
- Den GPS-Ort gibt es nur zum Kopieren. Ein Link zu einer Karte verriete ihn dem Anbieter.
- Werte über 500 Zeichen sind gekürzt, von Binärem steht nur die Größe da, und nach 300 Angaben ist Schluss.
- **Ohne Metadaten herunterladen** speichert das Bild neu: JPEG, PNG und WebP bleiben, alles andere wird JPEG. Von
  Animationen bleibt nur das erste Bild.
- Für Skripte: `POST /api/bilder/metadata`, das Bild als Body. Die Antwort ist JSON.

## PDFs ordnen

Auf der Webseite unter „Dokumente“: PDFs auswählen oder hineinziehen, Aufgabe wählen, „Start“, dann „Herunterladen“.

- **Zusammenfügen:** in der Reihenfolge der Liste. Zeilen lassen sich mit der Maus ziehen oder mit den Pfeilen verschieben.
  Titel, Lesezeichen und Links aus einem Inhaltsverzeichnis bleiben nur vom ersten PDF sicher erhalten.
- **Trennen:** jede Seite einzeln als ZIP, höchstens 500, oder bestimmte Seiten wie `1-3, 7` als ein PDF. Lesezeichen
  fallen dabei weg, manche Links im Dokument auch. Formularfelder werden zu festem Text, und Eingaben anderer Seiten
  sind nicht enthalten. Ließe sich eine Eingabe nicht richtig darstellen, lehnt die Toolbox das PDF ab; dann hilft es,
  das Formular vorher über „Drucken“ als neues PDF zu speichern.
- **Drehen:** alle oder bestimmte Seiten.
- **Komprimieren:** ohne sichtbaren Verlust. Bei Scans spart es kaum etwas.
- **Grenzen:** zusammen 30 MB und 50 PDFs. Geschützte gehen nicht, auch wenn nur das Bearbeiten gesperrt ist.
  Leicht beschädigte repariert die Toolbox. Fehlen Seiten oder das Ende der Datei, lehnt sie ab.
- Eine digitale Unterschrift wird durch jede Änderung ungültig.
- Die Toolbox speichert keine PDFs. Wer die Seite neu lädt oder sich abmeldet, verliert auch das Ergebnis.

## Metadaten aus Dokumenten entfernen

Unter „Dokumente“, Reiter „Metadaten“: ein PDF oder DOCX bis 30 MB auswählen. Die Seite zeigt Autor, Firma, Programm, Zeiten
und eigene Felder. „Alle entfernen“ lädt eine bereinigte Kopie herunter, das Original bleibt, wie es ist.

- **PDF:** auch XMP an Seiten, Bildern und in Formularen, Daten einzelner Programme, frühere Speicherstände, Reste
  gelöschter Inhalte und die Kennung der Datei. Danach ist es kein PDF/A mehr, und Illustrator kann es womöglich nicht
  mehr wie vorher bearbeiten.
- **DOCX:** auch das Vorschaubild, die Vertraulichkeitsstufe von Microsoft 365 und die Zeiten der Dateien darin. Felder
  im Text, die Autor oder Titel anzeigen, können danach leer sein.
- **Nicht entfernt** werden unter anderem Kommentare, nachverfolgte Änderungen, Anmerkungen, Anhänge, Unterschriften und
  Pfade zu anderen Dateien. Die Seite nennt sie mit Anzahl, auch dort stehen oft Namen. „Weitere Stellen“ sind Teile,
  die sie nicht kennt oder in denen ein gefundener Name noch einmal vorkommt. Metadaten von Bildern im Dokument prüft sie
  nicht.
- Die Toolbox liest die Kopie vor dem Ausliefern noch einmal. Ist etwas übrig, gibt es eine Fehlermeldung statt einer Datei.
- Geschützte Dokumente, DOCM und das alte DOC gehen nicht.
- Für Skripte: `POST /api/dokumente/metadata` antwortet mit JSON, `POST /api/dokumente/metadata/remove?type=pdf` (oder
  `docx`) mit der Kopie, jeweils das Dokument als Body.

## Dateien ablegen

Auf der Webseite unter „Dateien“: Datei auswählen oder hineinziehen, der Upload beginnt sofort. Auf einem anderen
Gerät anmelden und dort herunterladen.

- **Grenzen:** 1 GB je Datei, zusammen 10 GB und 1.000 Dateien je Nutzer. Nach 7 Tagen löscht die Toolbox die Datei.
  Beides lässt sich ändern, siehe [authelia.md](authelia.md).
- Jeder sieht nur seine eigenen Dateien. Öffentliche Links gibt es nicht.
- Der Tab muss offen bleiben, bis alles oben ist; andere Seiten der Toolbox sind in Ordnung. Nach einer Störung im
  Netz geht es an derselben Stelle weiter, nach dem Neuladen der Seite beginnt der Upload von vorn.
- Ordner gehen nicht, vorher als ZIP packen.
- Die Dateien liegen unverschlüsselt auf dem Server und nicht in den Sicherungen der Toolbox.
- Die Webseite schickt 20 MB je Anfrage. Meldet sie `client_max_body_size`, fehlt `32m` im nginx.

## QR-Codes und Passwörter

Auf der Webseite unter „Generatoren“. QR-Codes erzeugt die Toolbox auf dem Server und speichert dabei nichts, auch nicht im
Log. Passwörter entstehen nur im Browser, die Toolbox bekommt sie nie.

- **QR-Code:** Adresse, WLAN, Kontakt oder Text, gespeichert als PNG oder SVG. Der Code ist nicht verschlüsselt: Wer den
  fürs WLAN fotografiert, hat das Passwort.
- **Passwort:** 8 bis 128 Zeichen oder eine Passphrase aus 4 bis 10 deutschen Wörtern. Ab 60 Bit reicht es für Konten im
  Internet, ab 80 Bit auch für Verschlüsselung.
- Wer die Seite verlässt, verliert die Eingaben und das Passwort. Kopiertes bleibt in der Zwischenablage, bis etwas
  anderes kopiert wird, und manche Systeme gleichen sie mit anderen Geräten ab.

## 1. App bauen

Nötig ist das [.NET-11-SDK](https://dotnet.microsoft.com/download). Im Ordner der Toolbox:

```bash
packaging/desktop.sh osx-arm64   # Mac mit Apple-Chip
packaging/desktop.sh osx-x64     # Mac mit Intel-Chip
packaging/desktop.sh win-x64
packaging/desktop.sh linux-x64
```

Das Ergebnis liegt in `dist/<system>/`. Auf dem Zielrechner muss .NET nicht installiert sein. Die
Mac-App lässt sich nur auf einem Mac bauen. Unter Windows braucht das Skript die Git Bash.

Wer ohne das Skript baut: Avalonia, die Grundlage der App, schickt beim Bauen anonyme
Nutzungsdaten an den Hersteller. `AVALONIA_TELEMETRY_OPTOUT=1` schaltet das ab, das Skript setzt es
selbst. Die fertige App schickt nichts.

## 2. App starten

**Mac** (ab macOS 14): `Toolbox.app` zuerst nach „Programme“ ziehen, dann öffnen. Auf dem Mac, auf dem
sie gebaut wurde, geht das ohne Nachfrage.

Kam sie per AirDrop oder Download, blockiert macOS sie, denn sie hat kein Entwicklerzertifikat.
Dann einmal öffnen, die Meldung schließen und unter Systemeinstellungen > Datenschutz & Sicherheit
„Dennoch öffnen“ wählen.

**Windows:** den ganzen Ordner `win-x64` an einen festen Platz kopieren und `toolbox-desktop.exe`
starten. Kommt der Ordner von einem anderen Rechner, blockiert Windows das unsignierte Programm
womöglich: „Weitere Informationen“, dann „Trotzdem ausführen“. Fehlt das Symbol, steckt es vermutlich
hinter dem Pfeil „^“ neben der Uhr und lässt sich von dort in die Taskleiste ziehen.

**Linux:** den ganzen Ordner `linux-x64` an einen festen Platz kopieren. Für die Anmeldung braucht
die App `secret-tool` und einen Schlüsselbund wie GNOME Keyring oder KWallet:

```bash
sudo apt install libsecret-tools   # Debian, Ubuntu
```

Startet sie nicht, fehlt meist `libicu` oder `libfontconfig1`.

GNOME zeigt das Symbol nur mit der Erweiterung „AppIndicator“. Ohne Symbol öffnet ein weiterer Start
von `toolbox-desktop` das Fenster.

## 3. Verbinden

1. Beim ersten Start erscheint „Mit der Toolbox verbinden“. Adresse eintragen.
2. „Im Browser anmelden“ drücken und dort „Verbinden“ bestätigen.
3. Die App zeigt „Verbunden als <Name>“. **Prüfen, ob das der eigene Name ist**, denn an dieses Konto
   geht die Zwischenablage. Wenn nicht, unter „Einstellungen“ noch einmal „Im Browser anmelden“
   drücken. Der Name steht auch später in den Einstellungen.

Steht die Toolbox im eigenen Netz, fragt macOS womöglich, ob die App auf Geräte im lokalen Netzwerk
zugreifen darf. Ohne Erlaubnis erreicht sie die Toolbox nicht.

**Ohne Browser:** auf der Webseite unter „Tokens“ ein Token für „Skript oder App“ mit dem Modul Snippets anlegen, unter
„Token von Hand eintragen“ einfügen und „Mit Token verbinden“ drücken.

Die Verbindung gilt 90 Tage, danach bietet die App „Neu verbinden“ an. Geht ein Rechner verloren, das
Token „Desktop-App (<Name>)“ auf der Webseite widerrufen.

## 4. Benutzen

| | Mac | Windows |
|---|---|---|
| Zwischenablage senden | ⌃⌥C | Ctrl+Alt+C |
| Neuestes Snippet holen | ⌃⌥V | Ctrl+Alt+V |
| Fenster öffnen | Klick auf das Symbol | Klick auf das Symbol |
| Menü, auch zum Beenden | Rechtsklick auf das Symbol | Rechtsklick auf das Symbol |

- Die Tastenkombinationen lassen sich unter „Einstellungen“ ändern: Feld anklicken, neue drücken,
  speichern.
- Ist eine schon vergeben, sagt die App es und läuft weiter. Am Mac fällt das oft nicht auf; dann
  reagiert die Toolbox, und die andere App bekommt die Tasten nicht mehr.
- Nach einem Wechsel der Tastaturbelegung am Mac die App neu starten. Bis dahin liegen Buchstaben wie Y
  und Z für sie wohl noch auf den alten Tasten (nicht ausprobiert).
- Windows: Wer den Autostart im Task-Manager abschaltet, sieht das in der App nicht; der Haken bleibt.
- Die App verschickt nur Text, höchstens 1 MiB, und nur beim Senden. Unter Linux liest sie die
  Zwischenablage auch beim Holen, damit sie nichts überschreibt, was inzwischen hineinkam.
- Hinweise zur Anmeldung bleiben stehen: „Schließen“ anklicken oder im Fenster der App Escape drücken.

**Linux:** Die App kann hier keine Tastenkombinationen anlegen. In den Tastatureinstellungen des
Systems zwei eigene anlegen, die diese Befehle aufrufen:

```
/pfad/zu/toolbox-desktop send
/pfad/zu/toolbox-desktop latest
```

Am Mac und unter Windows gehen dieselben Befehle, am Mac mit
`/Applications/Toolbox.app/Contents/MacOS/toolbox-desktop`.

## 5. Neue Version

App beenden, neu bauen und die alte ersetzen. Adresse und Anmeldung bleiben.

**Am Mac** hält macOS die neu gebaute App für eine fremde und fragt beim ersten Start, ob sie auf den
Schlüsselbund zugreifen darf: Anmeldepasswort des Macs eingeben und **„Immer erlauben“** wählen. Mit
„Erlauben“ fragt es bei jedem Start wieder. Wer ablehnt, meldet sich in der App einfach neu an.

Wurde die App verschoben, unter „Einstellungen“ den Haken „Beim Anmelden am Rechner starten“ neu
setzen.

## Entfernen

Den Haken „Beim Anmelden am Rechner starten“ wegnehmen und speichern, die App beenden und löschen.
Dann das Token auf der Webseite widerrufen. Übrig bleiben die Anmeldung und ein Ordner mit den
Einstellungen. Die Anmeldung heißt in der Schlüsselbundverwaltung des Macs „Toolbox“; nach neu gebauten
Versionen können es mehrere Einträge sein, und alle dürfen weg. In der
Anmeldeinformationsverwaltung von Windows heißt sie `toolbox-desktop`.

| System | Ordner |
|---|---|
| Mac | `~/Library/Application Support/Toolbox` |
| Windows | `%APPDATA%\Toolbox` |
| Linux | `~/.config/Toolbox` |

## Was nicht ausprobiert ist

- **Windows:** gar nicht. Die App ist nur gebaut, und was hier über Windows steht, ist angenommen.
- **Linux:** nur, dass sie auf Debian ohne echte Oberfläche startet und dass `secret-tool` die
  Anmeldung behält. Nicht das Symbol, die Fenster und der Start beim Anmelden.
- **Mac:** Verbinden, Senden, Holen, Klick und Rechtsklick sind geprüft, aber mit nachgestellten
  Klicks und Tasten bei gesperrtem Bildschirm. Nicht geprüft sind echte Tasten, der Start beim
  Anmelden, mehrere Bildschirme und die Nachfragen von macOS.
- **Mac, Start bei ausgeschaltetem Bildschirm:** Die App wartet dann und erscheint, sobald er an ist.
  Dass sie wartet, ist geprüft, das Erscheinen danach nicht. Bis dahin antworten `send` und `latest`,
  dass der Bildschirm aus ist.
