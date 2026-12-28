# Ideensammlung: Werkzeuge für Entwickler, Admins und KI-Entwicklung

**Fortgeschrieben:** Öffentliche Routen, die Sperre für schwere Aufgaben, Einstellungen des Betreibers und die Angaben `os` und `serverOnly` stehen jetzt
im [Entwurf für Vertrag 1.0](2026-12-27-modul-vertrag-1-design.md). Wo sich beide widersprechen, gilt der Entwurf. Die Spalte „Stand“ unten beschreibt den alten Vertrag 1.1.

Stand: 27.12.2026 · Status: Sammlung, nichts davon ist beschlossen · Geprüft gegen `origin/main` (`68c2783`): Vertrag 1.1,
`docs/modul-vertrag.md`, `docs/modul-schreiben.md`, `src/Toolbox.Module`. Nichts davon wurde ausprobiert.

## Was ein Modul heute kann

| Geht | Geht nicht |
|---|---|
| nur Webseite (ohne Prozess), oder Webseite mit eigenem Prozess | öffentliche Routen ohne Login (nur für Module im Kern) |
| eigene SQLite-Datei, Daten je Nutzer, Rollen | Module rufen sich gegenseitig auf |
| MCP-Werkzeuge (nur mit Prozess) | von sich aus den Kern ansprechen: Der Kern ruft das Modul, nie umgekehrt |
| Skripte und Agenten per API-Token | Einstellungen des Betreibers, etwa Zugangsschlüssel |
| Recht `network`: ausgehende Verbindungen, **auch ins Heimnetz** | eigene Ports, WebSockets |
| regelmäßig arbeiten, höchstens stündlich, 10 Minuten am Stück | dauerhaft laufen: Ende nach 10 Minuten ohne Anfrage |
| Antworten fortlaufend senden, höchstens 10 Minuten | `IHeavyWork` (gemeinsame Sperre für schwere Aufgaben, nur im Kern) |

Speicher: Der Container hat 768 MB, jedes laufende Modul darf bis 256 MB Heap nehmen. Das spricht für wenige, thematisch
gebündelte Module statt vieler kleiner.

## Ideen und Machbarkeit

**Jetzt** = mit Vertrag 1.1 baubar. **Teilweise** = ein nützlicher Teil geht, etwas fehlt. **Braucht Kern** = erst nach einer
Erweiterung. ⭐ = Favorit aus der Diskussion.

### Prüfen und Umwandeln

| Idee | Stand | Wie, und was fehlt |
|---|---|---|
| JSON- und YAML-Prüfer, formatieren, umwandeln (auch TOML, CSV) | Jetzt | nur Webseite; Bibliotheken liegen im Paket. Für Agenten bräuchte es einen Prozess |
| Schema-Prüfung, bekannte Schemas | Jetzt | Schemas mitliefern; nachladen nur mit Prozess und `network` |
| Tool-Schema-Prüfer | Jetzt | Teil der Schema-Prüfung |
| JSON zu C#- oder TypeScript-Typen | Jetzt | nur Webseite |
| JWT, Base64, Hash, UUID, Regex, Zeitstempel, Cron, Diff, Subnetz | Jetzt | nur Webseite |
| Config-Helfer: `docker run` zu Compose, nginx, `chmod` | Jetzt | nur Webseite |

### KI-Entwicklung

| Idee | Stand | Wie, und was fehlt |
|---|---|---|
| ⭐ Prompt-Bibliothek, auch `CLAUDE.md`, Skills, Regeln | Jetzt | Prozess, Datenbank, MCP-Werkzeuge |
| ⭐ Schwärzen vor dem Teilen | Jetzt | Webseite; mit Prozess auch als MCP-Werkzeug |
| Agenten-Ablage (Notizen, Übergaben) | Jetzt | wie Prompt-Bibliothek; vorher gegen Snippets abgrenzen |
| ⭐ Rückfrage an mich | Teilweise | Frage anlegen und Antwort abfragen geht per MCP. Es fehlt: Benachrichtigung aufs Handy |
| Zu Markdown (PDF, DOCX, Webseite) | Teilweise | kleine Dateien gehen; große brauchen die gemeinsame Sperre. Webseiten brauchen `network` |
| MCP-Inspektor | Teilweise | entfernte Server über HTTP mit `network`; lokale Server über stdio nicht sinnvoll |
| Token- und Kostenschätzer | Teilweise | lokal nur ungefähr, Preisliste muss gepflegt werden |
| LLM-Mitschnitt (Proxy) | Teilweise | Der Kern entfernt `Authorization`: Der Schlüssel des Anbieters müsste im Modul liegen, der Client nutzt das Toolbox-Token. Passen die Clients dazu? Nicht geprüft |

### Admin und Netzwerk

| Idee | Stand | Wie, und was fehlt |
|---|---|---|
| DNS-Abfrage mit wählbarem Resolver | Jetzt | Prozess, `network`, DNS-Bibliothek. Alle Namen einer Domain aufzulisten geht nicht |
| Zertifikat-Check (Host oder PEM) | Jetzt | Prozess, `network`; PEM auch ohne Netz |
| Port-, HTTP-, Header-, TLS-, WHOIS-Check | Jetzt | Prozess, `network` |
| Mail-Check: SPF, DKIM, DMARC, Header | Jetzt | wie DNS-Abfrage |
| Ping, Traceroute | Offen | braucht vermutlich Rechte, die der Container nicht hat. Ausprobieren |
| Wake-on-LAN | Offen | UDP ist offen, ein Broadcast aus dem Docker-Netz erreicht das Heimnetz aber meist nicht |
| ⭐ Wächter: Zertifikate, Dienste, Cron-Pings, Backups | Teilweise | stündlich prüfen und Pings per Token annehmen geht. Es fehlen: Benachrichtigung, kürzere Abstände |
| ⭐ Benachrichtigungs-Eingang | Teilweise | eigene Skripte liefern per Token ab und die Seite zeigt es an. Andere Module erreichen ihn nicht |

### Entwickler-Dienste

| Idee | Stand | Wie, und was fehlt |
|---|---|---|
| HTTP-Client, `curl` importieren | Jetzt | Prozess, `network`. Siehe Risiko unten |
| ⭐ Request-Inspektor und Mock | Braucht Kern | Absender ohne Token brauchen öffentliche Routen, und die nehmen heute nur 4 KB an |
| Webhook-Empfänger | Braucht Kern | wie Request-Inspektor |
| OIDC-Tester | Offen | Der Rücksprung vom Anmeldedienst muss beim Modul ankommen. Nicht geprüft |

**Risiko bei `network`:** Ein HTTP-Client oder Port-Check erreicht jedes Gerät im Heimnetz, mit MCP-Werkzeugen auch ein
KI-Agent. Die Werkzeuge für Agenten sollten hinter einer Rolle liegen.

## Was in den Kern gehört

Drei Orte, nicht zwei:

1. **Kern (Vertrag):** nur, was ein Modul nicht selbst kann oder nicht selbst dürfen soll. Jede Zusage bleibt bis zur nächsten
   Hauptversion bestehen.
2. **Baukasten und SDK:** gemeinsamer Code, der beim Bauen **in jedes Paket kopiert** wird, wie heute `Toolbox.Kit` und
   `Toolbox.Module`. Zur Laufzeit hängt kein Modul von einem anderen ab.
3. **Modul:** alles andere.

So entsteht keine gemeinsame Modulschicht, die alle installiert haben müssen. Der Preis: Ein Fehler im Baukasten wird erst
behoben, wenn jedes Modul neu veröffentlicht ist.

**Prüffragen für den Kern.** Mindestens eine muss mit Ja beantwortet sein, und zwei echte Module müssen es brauchen:

- Ist es eine Sicherheitsgrenze (Login, Rechte, was von außen erreichbar ist)?
- Muss es laufen, während das Modul schläft?
- Gibt es das sinnvoll nur einmal (ein Eingang, eine Einstellung je Nutzer)?

### Kandidaten

| Kandidat | Empfehlung | Warum |
|---|---|---|
| **Benachrichtigungen** | Kern | alle drei Fragen Ja. Wächter, Rückfragen und Skripte brauchen es; Kanäle wie ntfy oder Mail werden einmal eingerichtet |
| **Öffentliche Routen für Pakete** | Kern, in Vertrag 1.0 | Sicherheitsgrenze. Nötig für Kurzlinks, Secret Drop, Webhooks. Die Grenze für den Inhalt müsste je Route wählbar sein |
| **Gemeinsame Sperre für schwere Aufgaben** | Kern, in Vertrag 1.0 | der Speicher gehört allen. Laut Bauplan M2 schon mit dem Umzug von Bilder vorgesehen |
| Kürzere Abstände als eine Stunde | kleine Erweiterung, erst mit dem Wächter | kein eigener Zeitplaner nötig |
| Einstellungen des Betreibers | Kern, in Vertrag 1.0, nur Zahlen | „Dateien“ braucht seine Grenzen auch als Paket |
| Zugangsschlüssel | noch nicht | jedes Modul kann sie in seiner Datenbank halten. Neu bewerten, wenn zwei Module dasselbe brauchen |
| Netzziele je Modul einschränken | noch nicht | bräuchte einen Proxy im Kern; bei Netzwerk-Werkzeugen ist das Heimnetz gerade das Ziel |
| Inhalt an ein anderes Modul übergeben („Öffnen mit“) | noch nicht | Komfort; Kopieren reicht vorerst |
| Module rufen Module auf | nein | genau daraus entsteht die versteckte Abhängigkeitsschicht |
| Editor mit Fehlerzeilen, Dateiablage per Ziehen, Tabelle, Diff-Ansicht | Baukasten | reine Oberfläche |
| JSON-, YAML-, DNS-, Zertifikats-Code | Modul; Bibliothek erst beim zweiten Nutzer | kein Grund für den Kern |

### Idee zu den Benachrichtigungen

Module können den Kern nicht ansprechen, und das sollte so bleiben. Ein Rückkanal ist nicht nötig:

- Ein Modul gibt Meldungen **in seiner Antwort** mit, etwa beim stündlichen Aufruf oder bei einem Werkzeug. Der Kern liest
  sie, prüft das Recht (`notify`, das der Admin bestätigt) und stellt sie zu.
- Skripte und Container liefern bei einer Route des Kerns ab, mit API-Token.
- Zustellung zuerst über **einen** Kanal (ntfy oder Webhook) und eine Liste in der Toolbox. Weitere Kanäle erst bei Bedarf.

Das ist ein Vorschlag, noch kein Entwurf. Offen ist unter anderem, wie schnell eine Meldung ankommen muss, wenn das Modul
gerade schläft.

## Lokaler Modus in der Desktop-App

Die Desktop-App startet den Server selbst, für Mac, Windows und Linux. Noch kein Entwurf.

**Entschieden (27.12.2026):**

- Der lokale Modus ist eine **eigene Umgebung** mit eigenen Daten. Eine Server-Installation bleibt eine Server-Installation,
  abgeglichen wird nichts.
- Auf Mac und Windows sind Module **nicht abgeschottet**, sie laufen mit allen Rechten des Nutzers. Die App sagt das
  deutlich.

**Vorschläge dazu, noch nicht entschieden:** Server als Kindprozess der App. Ein fester lokaler Nutzer, abgesichert durch ein
Geheimnis je Start. Anfangs nur Module aus dem eigenen Katalog.

**Was dafür fehlt** (aus dem Code gelesen, nicht ausprobiert): ein Start ohne OIDC, die ASP.NET-Laufzeit in der App, Pakete
mit Bibliotheken für das jeweilige System (heute nur Linux), `qpdf` für Dokumente.

### Unterstützte Systeme im Manifest

Vorschlag, jetzt in Vertrag 1.0: ein Feld `os` mit `linux`, `windows`, `macos`. Fehlt es, gilt nur `linux`, so bleiben heutige Pakete
gültig. Ebenso brauchen `downloads` und Programme unter `bin/` eine Angabe je System.

| Modul | Läuft auf | Aufwand für den Autor |
|---|---|---|
| nur Webseite | überall | `os` angeben |
| reines .NET | überall | `os` angeben, je System testen |
| mit nativen Bibliotheken (SQLite, Magick.NET) | wofür sie im Paket liegen | Bibliotheken mitpacken, das Paket wird größer (Grenze 200 MB) |
| mit externen Programmen (`qpdf`) | wofür es sie gibt | je System ein Programm liefern |

Der Build kann prüfen, ob für jedes genannte System die Bibliotheken im Paket liegen. Ob sie dort funktionieren, zeigt nur ein
Test auf dem System.

Module, die nur auf einem Server Sinn ergeben (öffentliche Links, Webhooks), brauchen zusätzlich eine Kennzeichnung. Auch das
ist nur ein neues Feld, kein neuer Hauptvertrag.

## Backlog

- **Modulschutz auf Mac und Windows:** prüfen, ob sich Module dort auch abschotten lassen. Bis dahin nur der Hinweis in der App.

## Mögliche Reihenfolge

1. **Vertrag 1.0** samt Umzug der vorhandenen Module, dann der Skill `neues-modul`.
2. **Ohne weitere Änderung am Kern, parallel:** Prüfen und Umwandeln, Prompt-Bibliothek, Netzwerk-Werkzeuge, dann Kurzlinks, Secret Drop und Request-Inspektor.
3. **Kern:** Benachrichtigungen, danach Wächter und Rückfragen.
