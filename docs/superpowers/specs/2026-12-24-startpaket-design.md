# Toolbox: Startpaket ohne vorhandenes Authelia

Stand: 2026-12-24 · Status: umgesetzt

## Zweck

Jemand ohne Authelia und ohne Reverse Proxy soll die Toolbox mit einer Datei und zwei Befehlen in Betrieb nehmen:
`docker compose run --rm einrichten`, dann `docker compose up -d`. Danach meldet er sich im Browser an.

**Nicht dabei:** reines Heimnetz mit eigener CA (kann später dazukommen), SMTP, ein gemeinsames Image mit Authelia.
`compose.example.yml` für Leute mit eigenem Authelia bleibt unverändert.

**Darf nicht passieren:**

- Ein Geheimnis steht im Repository, im Image, auf einer Befehlszeile oder im Log. Ausnahme: Der Schlüssel für den
  zweiten Faktor erscheint einmal am Terminal, sonst käme niemand hinein.
- Ein zweiter Lauf überschreibt etwas, oder ein abgebrochener hinterlässt eine halbe Einrichtung.
- Port 8081 ist über den Proxy erreichbar.

## Ansätze

| Ansatz | Vorteil | Nachteil |
|---|---|---|
| **eine `compose.yml` mit Hilfsdienst `einrichten`** (gewählt) | eine Datei, nichts zu installieren | Skript steht in YAML, `$` muss dort `$$` heißen |
| Shell-Skript neben der Compose-Datei | leichter zu lesen und zu prüfen | zwei Dateien, hängt an der Shell des Servers |
| eigenes Image zum Einrichten | sauberste Trennung | ein weiteres Image zu bauen und zu pflegen |

## Entscheidungen

- **Hilfsdienst im Authelia-Image.** Es bringt Shell, Schlüsselerzeugung und Prüfung der Konfiguration mit.
- **Derselbe Dienst sperrt den Start.** Alle anderen hängen von ihm ab. Bei `up` fragt er nichts, sondern prüft nur.
- **Alles entsteht in `.einrichten.*`** und wird am Ende mit einem Umbenennen zu `daten`. `daten/domain` ist das
  Zeichen für eine fertige Einrichtung.
- **Passwort mit `yescrypt` aus BusyBox.** `authelia crypto hash` nimmt es nur von einem Terminal mit sichtbarer
  Ausgabe oder von der Befehlszeile an. BusyBox liest es von der Standardeingabe.
- **Zweiter Faktor sofort Pflicht**, angelegt über `authelia storage user totp generate`, also ohne Nachricht.
  `skip_second_factor` erspart den Code per Mail bei weiteren Geräten. „Passwort vergessen“ ist aus.
- **Caddy liest seine Konfiguration aus einer Umgebungsvariable.** `configs` mit Inhalt in der Compose-Datei verträgt
  sich nicht mit `read_only`.
- **Festes Subnetz**, damit `Proxy__KnownNetworks` ohne Nachsehen stimmt; über `TOOLBOX_SUBNETZ` änderbar.
- **Authelia `4.39`, Caddy `2.11`:** Fehlerkorrekturen kommen mit `pull`, neue Funktionen nur bewusst.

## Prüfung

`.github/startpaket-testen.py` läuft in der CI mit dem frisch gebauten Image: Start ohne Einrichtung, falsche Eingaben,
Einrichtung, zweiter Lauf, verlorene `.env`, fehlender Ordner `daten`, Start mit Test-CA und Weiterleitung bis zu
Authelia. Mit `--behalten` bleibt alles für einen Test im Browser stehen.
