# Modul-Plattform, Teil 2: Katalog und Community-Module

Stand: 27.12.2026 · Status: freigegeben am 27.12.2026 · Grundlage: [Teil 1](2026-12-25-modul-plattform-design.md)

## Ziel

Ein Admin findet Module direkt auf der Seite „Module“ und installiert sie von dort. Zwei Arten von Quellen, wie bei Home Assistant mit HACS:

- **Der Katalog der Toolbox** ist eingebaut und enthält die Module aus diesem Repository.
- **Community-Module** kommen aus fremden Git-Repositories. Der Admin trägt deren Adresse ein.

Wer ein Modul schreibt, veröffentlicht es in seinem eigenen Repository und muss niemanden um Erlaubnis fragen.

**Misslungen wäre es,**
- wenn ein Community-Modul an die Daten eines anderen Moduls kommt, nur weil es dieselbe ID benutzt,
- wenn neuer Code aus dem Katalog läuft, ohne dass ein Admin ihn angestoßen hat,
- wenn die Toolbox ohne Internet schlechter läuft als heute.

**Nicht dabei:** Bewertungen und Downloadzahlen, eine Suche über alle Community-Module, private Repositories mit Anmeldung, automatische Updates aus dem Katalog, Signaturen, der Umzug von
Bilder, Dateien und Dokumente, öffentliche Routen (Vertrag 1.2).

**Was das am Anfang heißt:** Im Katalog steht zuerst nur Snippets, denn mehr Pakete gibt es noch nicht. Er füllt sich mit dem Umzug der übrigen Module. Community-Module gehen sofort.

## Vom Nutzer entschieden

- Ein normaler Katalog, dazu Community-Module über Git-Adressen, ähnlich wie Home Assistant.
- Aus Teil 1: Ein Admin installiert für alle. Es gilt „Installiere nur, wem du vertraust“.

## Wege

| Weg | Dafür | Dagegen |
|---|---|---|
| **Eine Datei `toolbox.json` im Repository, Pakete an beliebiger Adresse** | eine einfache Anfrage je Quelle, kein Server, geht mit mehreren Git-Diensten, mit Prüfsumme | der Autor muss die Datei bei jeder Version nachführen |
| Releases über die API von GitHub lesen, so wie HACS | der Autor braucht keine eigene Datei | nur GitHub. Ohne Anmeldung 60 Anfragen je Stunde und Adresse, geteilt mit allem anderen im Haus |
| Repository mit `git` holen | jeder Git-Server | `git` im Image, lädt ganze Repositories, und gebaute Pakete gehören nicht in Git |
| Container-Registry | Prüfsummen eingebaut | niemand kann dort eine Git-Adresse eintragen, für Autoren am schwersten |

**Empfohlen ist der erste Weg.** Den Nachteil nimmt ein fertiger Ablauf für GitHub Actions ab. Katalog und Community benutzen dasselbe Format und denselben Code.

## Die Adresse

Der Admin trägt ein, was er im Browser sieht: `https://github.com/berta/toolbox-wetter`, auf Wunsch mit `#branch`.

- Der Kern lädt `<adresse>/raw/<branch>/toolbox.json`, ohne Branch steht dort `HEAD`. Geprüft am 27.12.2026: GitHub, GitLab, Gitea und Codeberg (Forgejo) liefern so eine Datei aus, teils nach einer Weiterleitung.
- Nur `https`, auch nach Weiterleitungen, höchstens fünf. `.git` und `/` am Ende fallen weg, Groß- und Kleinschreibung im Hostnamen zählt nicht. Name, Passwort oder `?` in der Adresse lehnt der Kern ab, `git@…` mit dem Hinweis auf die `https`-Adresse.
- Adressen im eigenen Netz sind erlaubt, denn viele betreiben ihr Gitea zu Hause. Meldungen nennen nie den Inhalt einer Antwort.
- **Niemand schickt die Toolbox ins Heimnetz** (Nachtrag vom 27.12.2026, vom Nutzer freigegeben). Weiterleitungen, Pakete und Downloads einer Quelle dürfen nicht ins Heimnetz oder auf den Server selbst führen. Ausgenommen ist nur der Server, dessen Adresse der Admin selbst eingetragen hat und der schon beim Eintragen im Heimnetz lag. Geprüft wird die IP beim Verbinden, nicht der Name.

## `toolbox.json`

```json
{
  "format": 1,
  "name": "Bertas Module",
  "modules": [
    {
      "id": "wetter",
      "name": "Wetter",
      "description": "Wetter für deinen Ort",
      "versions": [
        {
          "version": "1.4.0",
          "contract": "1.0",
          "url": "https://github.com/berta/toolbox-wetter/releases/download/wetter-1.4.0/wetter-1.4.0.zip",
          "sha256": "…",
          "size": 1843200
        }
      ]
    }
  ]
}
```

- **Ein Repository darf mehrere Module anbieten**, eine Adresse genügt dafür.
- `versions` gibt es, damit auch ein älterer Kern etwas findet. Er nimmt die höchste Version, deren Vertrag und `arch` passen. `arch` ist freiwillig wie im Manifest. Dieselbe Version darf je Architektur einmal vorkommen. Passt die neueste nicht, steht dort „1.5.0 braucht Vertrag 1.2“.
- **Unbekannte Felder überliest der Kern**, anders als in `module.json`: Neue Felder sollen ältere Installationen nicht aussperren. Ein höheres `format` lehnt er mit klarer Meldung ab. Ist ein Eintrag falsch, fehlt nur dieser, und die Seite nennt den Grund.
- **Grenzen:** Datei 1 MB, 200 Module, 20 Versionen je Modul, 20 Adressen. Für Texte und IDs gelten die Regeln des Manifests.
- **Rechte und Downloads stehen hier absichtlich nicht.** Sie kommen aus dem Paket selbst. So kann die Liste nichts Harmloseres behaupten, als das Paket dann will.

## Installieren

1. „Ansehen“ lädt das Paket im Hintergrund auf den Server, mit Fortschritt: höchstens 200 MB und 10 Minuten, Größe und SHA-256 müssen stimmen.
2. Der Kern entpackt und prüft es wie einen Upload. ID, Version, Vertrag und `arch` müssen zum Eintrag passen.
3. Der Admin sieht die Rückfrage von heute, mit Rechten, Downloads und Rollen, dazu die Herkunft.
4. Installiert wird genau das Paket, das er gesehen hat. Bestätigt er nicht, verfällt es nach einer Stunde.

Danach gilt der Ablauf aus Teil 1 unverändert, auch Sicherung, Rückweg und Abbruch mitten in der Installation.

## Updates

- Der Kern fragt jede Quelle einmal am Tag, nach dem Start mit etwas Abstand, und wenn ein Admin „Nach Updates suchen“ wählt. Hat sich nichts geändert, kommt über `ETag` nur eine leere Antwort.
- **Aus dem Katalog kommt nichts von selbst.** Die Seite zeigt „Update 1.5.0 verfügbar“, in der Leiste steht für Admins eine Zahl an „Module“. Pakete aus dem Image spielt der Kern weiter selbst ein: Das neue Image hat der Betreiber selbst geholt.
- Ist eine Quelle nicht erreichbar, bleibt ihre letzte Liste stehen, mit Datum und Grund. Installierte Module laufen weiter.
- Nach „Zurück“ bleibt die übersprungene Version stehen, der Admin kann sie weiterhin selbst wählen.

## Herkunft

`state.json` merkt sich je Version, woher sie kam: Image, Katalog, Upload oder eine Community-Adresse.

- **Image und Katalog gelten als dieselbe Herkunft „Toolbox“** und dürfen einander aktualisieren.
- **Ein Community-Modul bekommt Updates nur von seiner Adresse.** Bietet eine andere Quelle dieselbe ID an, steht dort „Schon aus einer anderen Quelle installiert“. Zum Wechseln entfernt man das Modul zuerst.
- **Liegen noch Daten eines entfernten Moduls** aus anderer Herkunft da, sagt die Rückfrage: „Übernimmt die Daten von Wetter aus github.com/berta/toolbox-wetter“. Der Admin bestätigt das oder löscht sie vorher.
- **IDs aus dem Katalog sind geschützt.** Ein Community-Modul mit der ID `snippets` lässt sich nicht installieren, auch wenn Snippets hier nie installiert war. Es zählen die letzte bekannte Liste und die Pakete im Image, der Schutz gilt also auch ohne Internet.
- Kommt eine ID erst später in Katalog oder Image, bleibt das installierte Community-Modul bei seiner Quelle. Auch ein neues Image ersetzt es nicht von selbst. Heute täte es das, PR 2 ändert die Regel.
- **Upload** ersetzt wie heute jedes Modul. Danach bietet nur die Toolbox Updates an, sofern die ID ihr gehört.
- Gleiche Version, anderer Inhalt: Der Kern lehnt es ab wie heute.

Entfernt ein Admin eine Adresse, laufen ihre Module weiter, ohne Updates. Trägt er sie wieder ein, bekommen sie wieder welche.

## Vertrauen

| | Katalog | Community |
|---|---|---|
| Voreingestellt | an. `Modules__Catalog=false` schaltet ihn aus, eine andere Adresse ersetzt ihn, etwa für einen Fork | aus, `Modules__AllowCommunity=true` erlaubt das Eintragen |
| Server kann Dateien nicht abschotten | läuft mit Warnung, wie aus dem Image | läuft nur mit `Modules__AllowUnprotected=true`, wie ein Upload |
| Rückfrage | wie heute | zusätzlich Adresse und „Diesen Code hat niemand von der Toolbox geprüft“ |

- **Warum Community voreingestellt aus ist:** Wer eine Admin-Sitzung erbeutet, könnte sonst eine eigene Adresse eintragen und eigenen Code ausführen. Dasselbe gilt für den Upload, und der ist aus demselben Grund aus. Der Schalter liegt beim Betreiber auf dem Server.
  Wird er wieder ausgeschaltet, laufen installierte Module weiter, der Kern fragt die Adressen nur nicht mehr ab.
- **Warum keine Signaturen:** Die Prüfsumme schützt vor einem vertauschten Paket. Wer das Konto eines Autors übernimmt, ändert auch die Prüfsumme. Beim Katalog bekäme er zugleich das Image in die Hand. Dagegen hülfe nur ein Schlüssel außerhalb von GitHub, den jemand bei jeder Version von Hand benutzt.
- **Was bleibt:** Wechselt ein Repository den Besitzer oder wird sein alter Name neu vergeben, kommen Updates vom neuen Besitzer. Mehr Rechte muss der Admin bestätigen, den neuen Code sieht er nicht.
- **Datenschutz:** Quellen erfahren die IP des Servers und dass dort eine Toolbox läuft. Weder Version noch installierte Module oder Nutzer werden mitgeschickt.

## Die Seite „Module“

```
Module                          Vertrag 1.0   [Nach Updates suchen]
┌──────────────────────────────────────────────────────────────────┐
│ Snippets   1.0.0   aktiv                      Zugriff: Alle      │
│   Update 1.1.0 verfügbar   [Ansehen]                             │
└──────────────────────────────────────────────────────────────────┘
Weitere Module
┌──────────────────────────────────────────────────────────────────┐
│ Wetter     1.4.0   Community · github.com/berta/toolbox-wetter   │
│   Wetter für deinen Ort                              [Ansehen]   │
└──────────────────────────────────────────────────────────────────┘
Quellen
  Katalog der Toolbox                     zuletzt gefragt heute 09:12
  github.com/berta/toolbox-wetter         heute 09:12      [Entfernen]
  [Adresse eines Git-Repositorys ____________________]  [Hinzufügen]
```

- „Hinzufügen“ liest die Datei sofort und zeigt, was dort angeboten wird, oder warum es nicht geht. Gespeichert wird nur, was sich lesen ließ.
- Ist Community aus, steht statt des Felds, wie der Betreiber es einschaltet.
- Alle Texte aus Quellen sind reiner Text, die Adresse ist als Herkunft immer ganz zu sehen.
- Jede Änderung an Quellen steht mit Nutzer und Adresse im Log. Alles geht nur als Admin mit Browser-Sitzung.
- **Einrichtung:** Nach dem Abschließen landet der neue Admin auf der Seite „Module“, wenn der Katalog etwas anbietet, das noch nicht installiert ist. Eine zweite Auswahl in `/setup` entfällt: Vor dem Installieren muss er ohnehin sehen, was ein Modul will.

**Snippets bleibt im Image** und ist nach dem ersten Start ohne Zutun und ohne Internet da. Die Desktop-App braucht es. Andere Module kommen nach ihrem Umzug nur noch aus dem Katalog.

## Veröffentlichen

**Katalog:** Steht auf `main` eine neue `version` in einem `module.json` unter `src/Packages`, baut und prüft das CI dieses Paket, legt ein Release `modul-<id>-<version>` an und trägt es in `toolbox.json` auf dem Branch `katalog` ein.
Erst kommt das Paket, dann der Eintrag. Eine schon eingetragene Version ändert es nie. Aus den Paketen fällt alles heraus, was nur auf anderen Systemen als Linux läuft; so passt eines für beide Architekturen. Das Release gilt nicht als „Latest“, das bleibt der Toolbox vorbehalten.

**Sicherheitsupdates:** .NET selbst kommt mit dem Image. EF Core und SQLite liegen im Paket, dort hilft das wöchentliche Neubauen des Images nur Modulen aus dem Image. Meldet Dependabot eine Lücke, muss jemand die `version` der betroffenen Module erhöhen.

**Community:**
- **NuGet-Paket `Toolbox.Module`** (dazu `Toolbox.Abstractions`), damit ein Modul ohne dieses Repository baut. Der Baukasten und das Packen der ZIP stecken darin. Beide Namen waren am 27.12.2026 auf nuget.org frei. Die ersten beiden Zahlen sind die Vertragsversion.
- **Vorlage** `dotnet new toolbox-modul`: legt dasselbe an wie das Skript heute, dazu `toolbox.json` und den Ablauf für GitHub Actions.
- **Fertiger Ablauf für GitHub Actions:** baut das Paket, legt das Release an, rechnet Prüfsumme und Größe aus und führt `toolbox.json` nach. Wer woanders arbeitet, macht das nach Anleitung von Hand.

**Dafür brauchen wir dich:** ein Konto auf nuget.org und dort einmal die Freigabe für das CI (Trusted Publishing, ohne gespeicherten Schlüssel).

## Sprache

Nachtrag vom 27.12.2026, vom Nutzer entschieden: Englisch ist die erste Sprache, Deutsch die zweite. Es gilt immer, was der Client bevorzugt.

- Die erste Sprache aus der Liste des Clients, die Englisch oder Deutsch ist, gewinnt. Sonst Englisch. Eine Umschaltung gibt es nicht.
- Das gilt für Webseite, Desktop-App, Meldungen des Servers und öffentliche Seiten. Logs, API-Beschreibung und MCP-Beschreibungen sind nur Englisch, die Anleitungen bleiben vorerst Deutsch.
- Module bringen Übersetzungen in `module.json` und `toolbox.json` als `translations` mit. Das macht den Vertrag zu 1.1. Die öffentlichen Routen, bisher als 1.1 geplant, werden 1.2.
- Die deutschen Texte in diesem Entwurf sind die deutsche Fassung.

## Fertig, wenn

1. Eine neue Version von Snippets auf `main` erscheint ohne Handarbeit im Katalog. Eine laufende Toolbox zeigt sie an, ein Admin aktualisiert, die Daten bleiben.
2. Ein Modul aus einem fremden GitHub-Repository, erstellt nur mit Vorlage und Anleitung, lässt sich über die Adresse installieren und danach aktualisieren. Dasselbe geht einmal mit einem Repository auf Codeberg oder GitLab.
3. Abgelehnt werden: falsche Prüfsumme oder Größe, ein Paket mit anderer ID, Version oder anderem Vertrag als im Eintrag, `http` auch nach Weiterleitung, zu große Dateien, eine HTML-Seite statt JSON.
4. Ein Community-Modul mit einer ID aus dem Katalog oder aus anderer Quelle kommt nicht an vorhandene Daten, ohne dass die Rückfrage es sagt. Eine zweite Quelle kann kein Update unterschieben.
5. Ohne Internet startet die Toolbox gleich schnell, Snippets ist da, die Seite „Module“ antwortet sofort und nennt den Grund.
6. Ohne `Modules__AllowCommunity` weist die API das Eintragen ab. Nutzer ohne Recht und Tokens bekommen auf allen neuen Routen 403.
7. Die Seite ist bei 1280 und 390 px und nur mit Tastatur bedienbar, in Chrome und Safari.
8. `docs/authelia.md`, `docs/oberflaeche.md`, `docs/modul-schreiben.md`, `docs/modul-vertrag.md` und der Skill beschreiben den neuen Weg.

## Umfang

Vier PRs nacheinander, jeder für sich lauffähig. Der Sprach-PR kam nachträglich dazu und liegt zwischen 1 und 2:

| PR | Inhalt | Danach sichtbar |
|---|---|---|
| 1 | `toolbox.json` lesen, Herkunft, Installieren und Updates aus dem Katalog, Veröffentlichen im CI | Snippets im Katalog, Updates ohne neues Image |
| Sprache | Englisch und Deutsch nach Wunsch des Clients, Vertrag 1.1 mit Übersetzungen | alles in der eigenen Sprache |
| 2 | Adressen eintragen, Schalter, Regeln für gleiche IDs, Hinweise | Community-Module |
| 3 | NuGet, Vorlage, Ablauf für GitHub Actions, Anleitung | Module schreiben ohne dieses Repository |

**Rückweg:** Ein älteres Image kennt die neue Herkunft in `state.json` nicht und zeigt solche Module als gestört an, die Daten bleiben. Das steht in der Beschreibung von PR 1.

## Dem Umsetzer überlassen

Wo die letzte Liste und die Adressen liegen, genaue Uhrzeit der täglichen Abfrage, genaue Texte, Aufteilung der Klassen, Aufbau des CI-Ablaufs und wie Tests eine Quelle nachstellen.
