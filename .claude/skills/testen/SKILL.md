---
name: testen
description: Verwenden, wenn in der Toolbox (Toolbox.slnx) gebaut oder getestet wird, vor jedem Commit, Push oder PR, vor jeder Aussage wie „grün“, „behoben“ oder „schneller“, und wenn ein Ergebnis überrascht, z. B. 0 Tests, plötzlich alles grün, ein Fix ohne Wirkung oder ein Vergleich vorher/nachher.
---

# Testen, damit „grün“ etwas heißt

Die häufigste Panne in diesem Projekt war kein falscher Code, sondern ein Lauf, der gar nicht geprüft hat, was er sollte.
Deshalb zählt ein Lauf nur, wenn feststeht: **welcher Stand, welche Tests, wie viele.**

## Tests laufen lassen

Immer über das Skript, im Hauptordner des Repositorys:

```bash
bash .claude/skills/testen/scripts/testen.sh TokenTests PdfPageTests   # beim Arbeiten
bash .claude/skills/testen/scripts/testen.sh                           # alles, vor jedem Push
bash .claude/skills/testen/scripts/testen.sh -n 5 TokenTests           # mehrmals
```

Es baut zuerst, bricht bei einem Baufehler ab und meldet „ZÄHLT NICHT“, wenn keine Tests liefen, ein Teil abbrach oder sich
währenddessen Dateien änderten. Alles dauert zwei bis vier Minuten. In dieser Zeit nichts im Repository ändern.

Nur die letzte Zeile „GRÜN: … Tests“ ist ein Erfolg. Die Zahl mit dem letzten Lauf vergleichen: Sie sinkt nur, wenn du
Tests entfernt hast.

## Beweisen, dass ein Test etwas prüft

1. Test schreiben und **rot sehen**, aus dem erwarteten Grund. Ein Baufehler ist kein Rot.
2. Entstanden Test und Code zusammen, die Gegenprobe machen: die geprüfte Zeile ausbauen, Rot sehen, wieder einbauen. Danach muss
   `git diff` so aussehen wie vorher.
3. Bleibt es bei der Gegenprobe grün, prüft der Test nichts. Dann den Test ändern, nicht die Gegenprobe.

Sucht ein Test nach Verbotenem (deutscher Text, fremde Adressen, offene Routen), gehört zur Gegenprobe mehr als eine
Schreibweise: groß und klein, Satzanfang, kodiert.

## Eigene Skripte und Vergleiche

| Falle | Stattdessen |
|---|---|
| zsh zerlegt `$BEFEHL` nicht in Wörter, `*.cs` ohne Anführungszeichen bricht ab | Skript in eine Datei, mit `bash datei.sh` starten |
| `befehl \| grep …` meldet das Ergebnis von `grep` | `set -o pipefail`, das Ende des Befehls ausgeben |
| Leere Ausgabe wirkt wie „keine Fehler“ | Anzahl oder eine feste Schlusszeile verlangen |
| Text ersetzen trifft nichts oder zu viel | vor dem Ersetzen zählen: `assert s.count(alt) == 1` |
| Zwei Läufe teilen sich Dateien, Ports oder den Temp-Ordner | je Lauf eigener Ordner, `TMPDIR` setzen |
| Vorher/nachher unter verschiedenen Bedingungen gemessen | gleiche Architektur, gleiche Last, beide neu messen |

Images: `startpaket-testen.py` braucht `--platform linux/amd64`. Zeiten und Speicher am Mac nur mit einem arm64-Image messen,
amd64 läuft dort emuliert.

Stellt sich ein Lauf als ungültig heraus: sagen, wiederholen, seine Zahlen nirgends verwenden.

## Vor dem Commit und im PR

- Alle Tests gelten für genau den Stand, der eingecheckt wird. Danach noch etwas geändert? Noch einmal.
- Neue Route, Seite oder Tabelle: Einige Tests führen Listen davon (`Only_these_routes_are_anonymous`, `No_route_is_missing_above`).
  Sie laufen nur beim vollen Lauf mit.
- Zahlen und Aussagen im PR-Text aus der Ausgabe übernehmen, Übersprungenes getrennt nennen. Was nicht geprüft ist, steht als
  „nicht geprüft“ da.
- Beispiele, Pfade und Befehle in Anleitungen einmal so ausführen, wie sie dastehen.
- Wird das CI rot oder ein Test nur manchmal: Skill `wackelnde-tests`.
