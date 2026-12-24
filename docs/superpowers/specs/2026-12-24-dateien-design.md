# Modul „Dateien“: kleiner File-Drop

**Zweck:** Eine Datei bis 1 GB auf der Webseite ablegen und woanders wieder herunterladen, auch hinter Cloudflare
und nginx. Kein Archiv und keine Dateiverwaltung.

**Freigegeben am 24.12.2026 im Gespräch.** Grenzen der Zwischenstationen: Cloudflare lässt 100 MB je Anfrage durch,
nginx laut unserer Anleitung 32 MB. Beides gilt nur für Uploads, ein Download darf beliebig groß sein.

## Wege

| Weg | Urteil |
|---|---|
| Upload in Teilen, der Server hängt sie an eine Datei an; Download in einem Stück | **gewählt**: am Proxy ist nichts zu ändern, Download mit Bordmitteln des Browsers |
| Eine Anfrage je Datei | scheitert bei Cloudflare ab 100 MB |
| Teile getrennt speichern und im Browser zusammensetzen | nur in Chrome und Edge ohne Zwischenlager, kein Fortsetzen durch den Browser |
| Auf OpsDrop aufsetzen | zweiter Login, und OpsDrop kann keine Teile |

## Verhalten

- Seite „Dateien“: auswählen oder hineinziehen, der Upload beginnt sofort, eine Datei nach der anderen. Darunter die
  Liste mit Herunterladen und Löschen.
- Nur mit Anmeldung, jeder sieht nur seine eigenen Dateien. Keine öffentlichen Links.
- Fertige Dateien verschwinden nach 7 Tagen, angefangene Uploads nach 24 Stunden.
- Grenzen: 1 GiB je Datei, 10 GiB und 1.000 Dateien je Nutzer (angefangene zählen mit). Blieben auf der Platte
  weniger als 1 GB frei, lehnt der Server den Upload vor dem ersten Byte ab (507).
- Störungen im Netz überbrückt die Seite selbst: Sie fragt, wie viel angekommen ist, und macht dort weiter. Nach
  einem Neuladen der Seite beginnt der Upload von vorn.

## API unter `/api/dateien`

| Route | |
|---|---|
| `POST /` `{name, size}` | meldet eine Datei an und prüft alle Grenzen |
| `PUT /{id}/content?offset=n` | ein Teil, höchstens 25 MB; `n` ist, was schon da ist, sonst 409 |
| `GET /{id}` | mit `received`, auch für angefangene |
| `GET /` | fertige Dateien, Verbrauch und Grenzen |
| `GET /{id}/content` | die Datei, mit `Range` |
| `DELETE /{id}` | |

Ein Teil zählt erst, wenn er ganz da ist. Die Dateien liegen als `<id>.datei` in `Dateien:Directory` (Vorgabe
`dateien` im Datenordner), Name und Größe in der Datenbank. Das tägliche Backup enthält nur die Datenbank.

**KI-Agenten** können auflisten und löschen. Inhalte bekommen sie nicht, die gingen sonst durch das Modell.

**Nicht dabei:** Desktop-App, öffentliche Links, Ordner, Verschlüsselung auf der Platte, OpsDrop-CLI.
