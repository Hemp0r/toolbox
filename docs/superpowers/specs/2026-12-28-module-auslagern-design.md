# Die Module ziehen in ein eigenes Repository

Stand 28.12.2026, vom Nutzer bestätigt. Betrifft Bilder, Dateien, Dokumente, Generatoren und Snippets.

## Warum

Die Pull Requests der Toolbox sollen schneller geprüft sein, und ein Modul soll ein Update bekommen, ohne dass die Toolbox sich ändert.

## Ziele

- `Hemp0r/toolbox-module`, öffentlich: Jede Toolbox lädt die Module ohne Anmeldung.
- Die fünf Module liegen dort mit Historie und Tests und werden dort veröffentlicht, als Release auf GitHub und im Katalog (Branch `katalog`).
- Eine frische Toolbox hat weiter alle fünf Module, auch ohne Internet.

## Kein Ziel

- Alte Installationen. Die Katalogadresse in `Hemp0r/toolbox` entfällt ohne Übergang.
- Eine Release-Pipeline für die Toolbox. Bis es sie gibt, legt jeder Merge auf `main` das Image als `latest` ab.
- Ein SDK als NuGet-Paket.

## Wege

| Weg | Dafür | Dagegen |
|---|---|---|
| **Git-Submodul, gewählt** | Kommt direkt von GitHub. Die Tests der Module starten den ganzen Kern samt seinen Testhelfern, und beides ist dann da. | Braucht ein Modul etwas Neues vom Kern, sind es zwei Pull Requests. |
| NuGet-Pakete | Sauberer für fremde Entwickler | Der Kern für die Tests steckt nicht darin. nuget.org braucht Konto und Schlüssel, GitHub Packages auch zum Lesen eine Anmeldung. |
| Image ohne Module | Am einfachsten | Eine neue Toolbox wäre leer und bräuchte Internet. |

## Aufbau

**Toolbox**

- `src/Packages` behält nur `Directory.Build.props`, `.targets` und `PageOnly.targets`: Damit baut jedes Modul, auch im anderen Repository.
- Eine Datei nennt je Modul Version und SHA-256. Der Bau des Images lädt genau diese Pakete aus den Releases und bricht ab, wenn die Prüfsumme nicht stimmt.
- Die Tests des Kerns benutzen dieselben Pakete. So ist geprüft, was zusammen ausgeliefert wird.
- Der voreingestellte Katalog ist der des neuen Repositorys.

**toolbox-module**

- `toolbox/` ist das Submodul auf einem festen Stand. Einstellungen für den Build und Testhelfer kommen von dort.
- Das CI prüft jeden Pull Request. Ein Merge auf `main` veröffentlicht jede Version, die noch nicht im Katalog steht.
- Eine veröffentlichte Version ändert sich nie mehr.

## Reihenfolge

1. Toolbox-Branch: Module und ihre Tests heraus, Build und Testhelfer dafür vorbereiten.
2. `toolbox-module` anlegen, Submodul auf diesen Stand, grün bekommen, Module veröffentlichen.
3. Toolbox-Branch: Versionen und Prüfsummen eintragen, prüfen, Pull Request. Gemergt wird er vom Nutzer.
