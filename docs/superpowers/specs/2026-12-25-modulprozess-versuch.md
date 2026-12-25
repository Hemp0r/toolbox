# Versuch: Module als eigene Prozesse

Stand: 25.12.2026 · Status: abgeschlossen, Code verworfen · Grundlage für den Entwurf der Modul-Plattform

## Aufbau

Ein nachgebauter Mini-Kern (Installieren, Starten, Weiterleiten, Rahmen der Webseite, nachgemachte Anmeldung) und das
Modul Snippets als eigener Prozess am Unix-Socket. Der Backend-Code des Moduls kam **unverändert** aus `src/Modules/Toolbox.Snippets`.
Container abgesichert wie in `compose.example.yml` (Nutzer 99, ohne Rechte, schreibgeschützt, 768 MB), dazu Volumes für `/modules` und
`/data`. Gemessen auf einem Mac mit Docker, arm64, Kernel 7.0.

## Ergebnisse

| Frage | Ergebnis |
|---|---|
| Installieren im Betrieb | 0,4 s mit Prüfsumme und nachgeladenem `qpdf`, ohne Neustart des Kerns |
| Update bei laufenden Anfragen | 200 von 200 Anfragen erfolgreich, die langsamste 0,22 s, Daten erhalten |
| Erster Aufruf eines gestoppten Moduls | 0,37 s, vorkompiliert (ReadyToRun) 0,22 s; Paket dafür 7 statt 3 MB |
| Speicher je laufendem Modul | rund 65 bis 90 MB anteilig, davon 16 bis 45 MB eigener |
| Kern und 5 laufende Module | 235 MB eigener Speicher; die heutige Toolbox im Leerlauf 98 MB |
| Speicher läuft voll | das Modul wird beendet, der Kern läuft weiter. Auch ein unbeteiligtes Modul traf es, es startete beim nächsten Aufruf neu |
| Falsche Prüfsumme, Vertrag 2.0 | abgelehnt, nichts installiert |
| Deaktivieren, Entfernen, neu installieren | 404, Daten bleiben und sind danach wieder da; Löschen der Daten ist ein eigener Schritt |
| `qpdf` aus dem Modulordner | läuft, gebaut unter Ubuntu 24.04, ausgeführt unter 26.04, mit eigenen Bibliotheken und eigenem Lader |

### Trennung mit Landlock

Ein kleines C-Programm setzt die Regeln und startet dann das Modul. Ohne diesen Schutz konnte das Modul **alles** aus der Tabelle.

| Vom Modul aus | Mit Schutz |
|---|---|
| Daten des Kerns und anderer Module, auch über `/proc` | gesperrt |
| Speicher, Umgebung und Signale anderer Prozesse | gesperrt |
| eigenes Paket ändern, Programm in eigene Daten legen und starten | gesperrt |
| TCP, auch zum Kern | gesperrt |
| **UDP** | **möglich**, damit ließen sich Daten hinausschicken |
| Socket eines anderen Moduls | Verbinden möglich, ohne dessen Geheimnis kommt 403 |

Das schützt vor Fehlern und Übergriffen, nicht sicher vor einem bösartigen Modul.

### Webseite im iframe

`sandbox="allow-scripts allow-downloads allow-forms"`, ohne `allow-same-origin`. Das Modul spricht nur über einen `MessageChannel` mit dem
Rahmen, und der ruft nur `/api/<id>/` auf.

| | Chrome | WebKit |
|---|---|---|
| Laden, Speichern, Höhe anpassen | geht | geht |
| Datei hochladen, herunterladen, kopieren | geht | nicht geprüft |
| Sitzung abgelaufen: Rahmen merkt es | geht | nicht geprüft |
| Rahmen lesen, Cookie, API direkt, wegnavigieren, fremde API über die Brücke | gesperrt | gesperrt |

- Dateien des Moduls brauchen ein Ticket in der Adresse, denn der iframe schickt kein Cookie mit.
- Der iframe hat kein `localStorage`. Entwürfe muss der Rahmen aufheben.
- In der eingebetteten Ansicht der Claude-App laden Stil und Skript im iframe nicht. In echtem Chrome schon.

## Folgen für den Entwurf

1. Eigener Prozess je Modul, Start bei Bedarf, Ende nach Leerlauf. Alle gleichzeitig dauerhaft laufen zu lassen kostet zu viel Speicher.
2. Module ohne Backend (QR-Code, Passwörter) bekommen keinen Prozess.
3. Bestehender Backend-Code lässt sich über einen Adapter weiterverwenden. Die Blazor-Seiten müssen neu gebaut werden.
4. Der Kern hält je Modul ein Geheimnis und prüft Pakete vor dem Einspielen.
5. UDP bleibt offen und muss als Grenze genannt werden.

## Nicht geprüft

Kernel von Unraid, amd64, MCP-Werkzeuge über die Prozessgrenze, Bilder und PDFs mit großem Speicherbedarf, Beenden nach Leerlauf,
echte Anmeldung über Authelia, Kopieren in Safari und auf dem iPhone, Bedienung mit Vorleser, WebView auf Windows und Linux.
