---
name: absichern
description: Verwenden beim Entwerfen, Planen und Bauen neuer Funktionen in der Toolbox und vor der Prüfung oder dem PR, besonders bei neuen Routen, Seiten, Formularen, Prozessen, Migrationen, Installieren, Aktualisieren, Wiederherstellen, beim Filtern von Pfaden, Kopfzeilen, Links oder HTML, bei fremden Inhalten aus Modulen und wenn ein Statuscode oder Text eine neue Bedeutung bekommt.
---

# Absichern

Bei jedem Zweig fand erst ein frischer Prüfer ernste Lücken, obwohl alle Tests grün waren. Es waren immer dieselben Arten. Diese
Fragen stellst du deshalb vorher.

## So benutzen

Für jede neue Funktion die passenden Zeilen auswählen und **in den Bauplan** (dort unter „Review Focus“) oder, ohne Plan, in deine
Antwort schreiben:

| Frage | Was kann hier passieren? | Test oder Stelle, die es verhindert |
|---|---|---|

Jede Zeile endet mit einem Testnamen, einer Codestelle oder „offen, weil …“. „Passt schon“ ist keine Antwort.

## Die Fragen

**1. Filtert etwas Eingaben oder Ausgaben?** Erlaubtes aufzählen, nicht Verbotenes. Erst so auflösen, wie der Empfänger es tut, dann prüfen.
- Browser entfernen Tab und Zeilenumbruch aus Adressen, aus `.<Tab>.` wird `..`. Entities und `\` werden erst später zu Links.
- Kopfzeilen eines Moduls können den Proxy steuern (`X-Accel-Redirect`).
- Ruft der Server eine fremde Adresse ab, auch über eine Weiterleitung: Darf sie ins Heimnetz oder auf den Server selbst zeigen?
- Tests: kodiert, mit Steuerzeichen, mit Umlauten, groß und klein.

**2. Was, wenn es genau in der Mitte abbricht?** Für jeden Schritt: Prozess beendet, Platte voll, Verbindung weg, Datei gesperrt.
- Kommt es beim nächsten Start von selbst wieder in Ordnung, ohne dass jemand Dateien löschen muss?
- Braucht das Zurücknehmen selbst Platz, Netz oder eine lesbare Datei?
- Was tut der Nutzer nach dem Fehler als Nächstes, etwa Entfernen und neu installieren? Auch das muss gehen.

**3. Bekommt ein Statuscode, Feld oder Zustand eine neue Bedeutung?** Alle suchen, die ihn auswerten: Webseite, Desktop-App, `Toolbox.Client`,
Agenten, Anleitungen.
- 404 hieß „gelöscht“, dann auch „Modul abgeschaltet“: Die Seite meldete Erfolg, obwohl nichts gelöscht war.

**4. Zweiter Tab, zweiter Nutzer, zweiter Klick?**
- Im anderen Tab meldet sich jemand anderes an: Bleiben Entwurf oder Daten des Vorigen stehen?
- Zwei Tabs schließen dasselbe ab: Führt der Link danach wirklich weiter oder im Kreis?

**5. Verlässt jemand die Seite, während noch etwas lädt?** Nach jedem `await` kann sie weg sein: `_disposed` prüfen, bevor etwas benutzt oder
angelegt wird. Kein Test findet das von selbst. Seiten von Modulen schließt die Toolbox beim Verlassen, außer sie melden `busy()`.

**6. Endet wirklich alles?** Abschalten, Absturz, Zeitlimit: auch Kindprozesse, Temp-Dateien, belegte Plätze in Warteschlangen. Und darf danach
sofort jemand neu starten?

**7. Stimmt jede Zusage wörtlich?** „Erreicht nur sein eigenes Modul“, „wirft nie“, „ohne Cookie“ in Kommentar, Anleitung und Vertrag: den
Versuch machen, sie zu brechen, in Chromium **und** WebKit. WebKit schickt Cookies, wo Chromium keine schickt.

**8. Hilft die Fehlermeldung dem, der sie liest?** Sie nennt die echte Ursache und einen Schritt, den genau dieser Nutzer tun kann. Ein nacktes 500 und
„abgestürzt“ bei einem harmlosen Umlaut schicken ihn in die falsche Richtung.

**9. Mit der Tastatur und auf 390 Pixeln?** Nach einer Aktion liegt der Fokus nicht auf `BODY`: Knöpfe mit `aria-disabled` sperren, nicht mit
`disabled`. Elemente, die noch gebraucht werden, nicht aus der Seite nehmen, etwa das Dateifeld während des Hochladens.

## Nutzertexte

Englisch im Code als `T($"…")`, Deutsch in `de.json` oder `web/texte.js`; Log, API-Beschreibung und Werkzeuge für Agenten nur Englisch.
`TranslationTests` findet Fehlendes. Was es nicht findet:

- Heißt ein Typparameter `T`, verdeckt er die Funktion. `TResult` nehmen.
- `const string` mit `T(…)` geht nicht, eine Eigenschaft daraus machen.
- Dieselbe Sache in Webseite und Desktop-App gleich übersetzen.

## Vor dem PR

Alle Tests (Skill `testen`), Image bauen und `.github/image-testen.sh` und `module-testen.py` darauf laufen lassen, wenn Host, Prozesse
oder Pakete betroffen sind. Einen frischen Prüfer vorschlagen und ihm die Tabelle mitgeben. Seine Funde zuerst als roten Test nachstellen.
