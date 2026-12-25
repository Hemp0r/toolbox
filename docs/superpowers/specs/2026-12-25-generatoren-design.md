# Paket A: Generatoren

Stand: 25.12.2026 · Status: wartet auf Freigabe · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

QR-Codes und Passwörter schnell selbst erzeugen, ohne sie einer fremden Webseite anzuvertrauen. Beides entsteht nur im
Browser. Die Toolbox bekommt weder Inhalt noch Passwort zu sehen.

**Nicht dabei:** Passwörter speichern oder prüfen, Logos und Farben im QR-Code, QR-Codes lesen, Werkzeuge für KI-Agenten.

**Misslungen wäre es,** wenn ein Passwort oder WLAN-Schlüssel den Browser verlässt oder nach dem Verlassen der Seite noch
irgendwo steht.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Ort | nur im Browser | Modul im Kern: Geheimnisse gingen unnötig über das Netz |
| QR-Bibliothek | `Net.Codecrete.QrCodeGenerator` (MIT), ohne Abhängigkeiten, schreibt SVG und PNG | `QRCoder` (MIT): zieht `System.Drawing.Common` mit; selbst schreiben: viel Code für Gelöstes |
| Wortliste | `de-7776-v1` von dys2p (CC0), 7776 deutsche Wörter ohne Umlaute | englische EFF-Liste: für deutsche Nutzer schwerer zu merken |

## QR-Code, `/generatoren`

- **Inhalt:** Adresse, WLAN, Kontakt oder Text, wie im Mockup.
  - WLAN: Name, Passwort, Verschlüsselung (WPA oder keine), verstecktes Netz. Sonderzeichen werden so maskiert, dass Handys
    sie richtig lesen.
  - Kontakt: Name, Telefon, E-Mail, Firma, als vCard. Nur der Name ist Pflicht.
  - Adresse: Fehlt `https://`, wird es ergänzt und steht sichtbar unter dem Code.
- Die Vorschau entsteht beim Tippen. Darunter steht, was im Code steckt.
- **Speichern** als PNG (mindestens 1000 Pixel breit) oder SVG, immer schwarz auf weiß mit Rand, auch bei dunkler Oberfläche.
- Passt der Inhalt nicht in einen QR-Code, steht das da, statt dass die Vorschau verschwindet.

## Passwort, `/generatoren/passwort`

- **Passwort:** 8 bis 128 Zeichen, voreingestellt 20. Groß, klein, Ziffern und Sonderzeichen einzeln abwählbar, mindestens
  eine Gruppe bleibt an. Jede gewählte Gruppe kommt mindestens einmal vor. Verwechselbare Zeichen wie `l`, `1`, `O` und
  `0` lassen sich weglassen.
- **Passphrase:** 4 bis 10 Wörter, voreingestellt 6. Trennzeichen wählbar, auf Wunsch mit großen Anfangsbuchstaben und einer
  Ziffer.
- Beim Öffnen und nach jeder Änderung steht sofort ein neues da. Knöpfe: „Neu“ und „Kopieren“.
- Die Stärke steht als Zahl in Bit da, berechnet aus Länge und Vorrat, mit einem Satz zur Einordnung.
- Zufall kommt nur aus `RandomNumberGenerator`, im Browser also aus dessen Web Crypto, und gleichmäßig verteilt.
- Das Passwort steht nur auf der Seite: nicht in der Adresse, nicht im Speicher des Browsers, nicht im Log. Nach dem
  Seitenwechsel ist es weg. Die Zwischenablage gehört dem System, dort bleibt es nach dem Kopieren.

## Fertig, wenn

1. Tests decken Maskierung bei WLAN und Kontakt, Grenzen, Zeichengruppen und die Wortliste (7776 verschiedene) ab.
2. Ein erzeugter QR-Code jeder Art wird von einem unabhängigen Leser richtig gelesen, das WLAN auch mit `;`, `:` und `\` im
   Passwort.
3. In der Netzwerkansicht des Browsers gibt es beim Erzeugen, Kopieren und Speichern keine Anfrage.
4. Beide Seiten bei 1280 und 390 px und nur mit der Tastatur geprüft, ganze Suite grün.

## Umfang

Ein PR. Betroffen sind nur `src/Toolbox.Web`, `Directory.Packages.props`, die Tests der Webseite und `docs/oberflaeche.md`.
Der Bereich „Generatoren“ steht schon in `Areas.cs`. Die Herkunft der Wortliste steht neben der Datei.
