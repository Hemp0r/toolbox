# Was Browser in Modulseiten zulassen: Ergebnis des Versuchs

Ein Wegwerf-Server auf `localhost` lieferte einen Rahmen und darin einen iframe mit `sandbox="allow-scripts allow-downloads allow-forms"`, `allow="clipboard-write"` und den Kopfzeilen, die der Kern setzen soll. Geprüft am 26.12.2026.

| Frage | Chrome 159, Chromium 161 | WebKit 27.2 (Playwright) | Safari 27.3 im iPhone-Simulator |
|---|---|---|---|
| Skript, `import`, Stil und Schrift mit `'self'`, mit ausgeschriebener Adresse, mit Pfad | geht, alle Formen | geht, alle Formen | geht, alle Formen |
| Kopieren im iframe, sofort und als Versprechen nach 1 Sekunde | geht ¹ | geht | geht, Zwischenablage nachgesehen |
| Kopieren über den Rahmen, sofort, nach 1 Sekunde, als Versprechen | geht ¹ | geht | geht, Zwischenablage nachgesehen |
| `Blob`, `File`, `ArrayBuffer` mit 30 MB durch den Kanal | geht | geht | geht |
| Fortschritt beim Hochladen, Antwort in Stücken | geht | geht | geht |
| klassischer Worker aus `blob:`, darin WebAssembly | geht | geht | geht |
| Worker als Modul (`type: "module"`) aus `blob:` | **geht nicht** | geht | geht |
| Datei herunterladen im iframe (`a[download]`) | geht | **geht nicht** | nicht geprüft |
| Datei herunterladen über den Rahmen | geht | geht | geht, Safari fragt wie immer |
| Scrollen, Tastatur im Textfeld, quer und hoch | nicht geprüft | nicht geprüft | geht |

¹ In Chrome geprüft. Dem Chromium von Playwright fehlt ohne Fenster die Erlaubnis für die Zwischenablage, Tests müssen sie erteilen.

## Was daraus folgt

- **Speichern über den Rahmen.** WebKit lehnt `a[download]` im iframe ab, weil die Adresse `blob:` nicht zu `frame-src 'self'` des Rahmens passt. `frame-src` wird dafür nicht gelockert. Das SDK bekommt `save(name, data)`, und der Rahmen speichert.
- **`worker(path)` startet nur klassische Worker,** wie geplant.
- **`webrtc 'block'` entfällt.** Kein Browser kennt die Angabe, sie schreibt nur eine Warnung in die Konsole.
- **CSP mit `'self'` und zusätzlich der Adresse.** Die engere Form mit Pfad ginge auch. Sie bräche aber jede Modulseite, sobald ein Proxy den Port nicht weitergibt, und bringt kaum etwas: Aus dem iframe geht kein Cookie mit.

## Nicht geprüft

Ein echtes iPhone, Firefox und ältere Versionen von Safari. Safari auf dem Mac prüft der Nutzer.
