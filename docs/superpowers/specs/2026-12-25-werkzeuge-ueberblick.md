# Neue Werkzeuge: Überblick und Reihenfolge

Stand: 25.12.2026. Hält fest, was für alle Pakete gilt. Jedes Paket bekommt einen eigenen kurzen Entwurf.

## Pakete

| Paket | Werkzeuge | Modul | Wartet auf |
|---|---|---|---|
| **F1 Webseite** | Seitenleiste, Seiten melden sich selbst an | – | – |
| **F2 Kern** | Module werden gefunden, gemeinsame Sperre für schwere Aufgaben | – | – |
| **A Generatoren** | QR-Code, Passwörter | keins, nur im Browser | F1 |
| **B Bilder** | Größe ändern, Metadaten anzeigen, Verpixeln | `bilder` | F1, F2 |
| **C Dokumente** | PDF, Umwandeln, Metadaten | `dokumente` | F1, F2 |
| **D0 Öffentliche Routen** | Zugriff ohne Login, eng begrenzt | – (Kern) | F2 |
| **D1 Kurzlinks** | Link Shortener | `links` | F1, D0 |
| **D2 Secret Drop** | einmal lesbare Nachrichten | `secrets` | F1, D0 |

F1 und F2 laufen gleichzeitig, danach A, B, C und D0, zuletzt D1 und D2. Innerhalb von B und C folgen die PRs
aufeinander, weil sie denselben Code ändern. Jedes Paket hat eigenen Branch, eigene Session und eigenen PR.

**Zurückgestellt:** Audio Converter, Archive Manager, OCR. Damit entfällt auch ein Umbau für Aufgaben über 30 MB
oder 90 Sekunden.

## Entschieden

- **Navigation:** Seitenleiste mit den Bereichen Snippets, Dateien, Bilder, Dokumente, Teilen, Generatoren, darunter
  Tokens und Abmelden. Werkzeuge eines Bereichs sind Reiter. Snippets bleibt die Startseite.
  [Mockup, Variante A](https://claude.ai/artifact/JeuoavzgPje1jghoMbRr5D)
- **Kurzlinks und Secret Drop:** „Ohne Login erreichbar“ ist je Eintrag wählbar und standardmäßig aus. Anlegen und
  Verwalten geht nur mit Login.
- **Verpixeln** geht nur von Hand, ohne automatische Erkennung.

## Vorgaben für D, von Claude vorgeschlagen

- Unbekannte und abgelaufene Kurzlinks führen ohne Login zur Anmeldung, genau wie geschützte.
- Secret Drop verschlüsselt im Browser, der Schlüssel steht nur im Link hinter `#`. Die Öffnen-Seite ist deshalb immer
  öffentlich und hebt den Schlüssel im Browser auf, bevor sie zum Login führt. Er geht nie an die Toolbox oder Authelia.
- Der Inhalt erscheint erst nach einem Klick, sonst verbraucht ihn schon die Linkvorschau eines Messengers.
- Öffentliche Aufrufe haben ein Anfragelimit.
- Secret Drop liegt unter `/teilen`, Kurzlinks unter `/teilen/links`. Jeder Bereich braucht eine Seite unter seiner eigenen
  Adresse, deshalb kommt D2 vor D1 in `main`.

## Noch offen, jeweils im Entwurf des Pakets

- **C:** Reicht DOCX nach PDF in einfacher Qualität, oder darf das Image für LibreOffice deutlich wachsen?
