# Paket D: Teilen

Stand: 25.12.2026 · Status: freigegeben · Gehört zum [Überblick](2026-12-25-werkzeuge-ueberblick.md)

## Ziel

Etwas an andere weitergeben: eine geheime Nachricht, die sich nur einmal lesen lässt, und Kurzlinks. Je Eintrag ist wählbar, ob er ohne
Login erreichbar ist, voreingestellt ist nein. Dafür bekommt die Toolbox zum ersten Mal einen öffentlichen Bereich, unter einer eigenen Adresse.

**Nicht dabei:** Dateien verschicken, zusätzliches Passwort je Eintrag, Klickzähler, mehrere öffentliche Adressen, Desktop-App. Das Startpaket
richtet keine öffentliche Adresse ein.

**Misslungen wäre es,** wenn unter der öffentlichen Adresse irgendetwas anderes von der Toolbox antwortet, oder wenn die Toolbox eine geheime
Nachricht lesen kann.

## Wege

| Thema | Gewählt | Verworfen |
|---|---|---|
| Öffentliche Links | eigene Adresse (vom Nutzer entschieden): kurz, und das Login-Cookie der Toolbox kommt dort nie an | Adresse der Toolbox: nichts einzurichten, aber Öffentliches und Angemeldetes auf einer Seite |
| Trennung | eigener Port 8082 im Container, wie schon 8081 für KI-Agenten: Was dort ankommt, sieht nur Öffentliches, egal was in den Kopfzeilen steht | nach dem Host der Anfrage: Schon `link.example.com.` mit Punkt am Ende käme an der Prüfung vorbei; `AllowAnonymous` in Modulen: ein Versehen macht eine Route öffentlich |
| Verschlüsselter Inhalt | als Datei unter `/data/secrets`, die Datenbank kennt nur die Liste | in der Datenbank: läge weiter in den Sicherungen, und nach dem Zurückspielen wären gelesene Nachrichten wieder lesbar |
| Schlüssel der Nachricht | nur im Link hinter `#`, daraus leitet der Browser alles ab | Schlüssel auf dem Server: dann könnte die Toolbox mitlesen |

Im Folgenden steht `toolbox.example.com` für die Toolbox und `link.example.com` für die eigene Adresse.

## D0: Öffentliche Adresse (Kern)

- Einstellung `Share__Url`, etwa `https://link.example.com`. Nur https, ohne Pfad. Ungültiges verhindert den Start. Sie öffnet Port 8082
  (`Share__Port`) und bestimmt, wie die Links aussehen. **Ohne sie ist der Port zu und nichts öffentlich:** Der Schalter „Ohne Login erreichbar“ ist
  dann gesperrt und nennt den Grund. Alles mit Login geht trotzdem.
- An Port 8082 gibt es nur eigens dafür angemeldete Routen, alles andere ist 404: Webseite, `/login`, `/signin-oidc`, `/api`, `/docs`, `/health`,
  `/mcp`. Umgekehrt gibt es die öffentlichen Routen am normalen Port nicht. Cookies und Tokens wertet die Toolbox an 8082 nicht aus.
- Ein Modul meldet öffentliche Routen über eine zweite, freiwillige Schnittstelle `IPublicModule` an. Ältere Module laufen unverändert weiter.
  `AllowAnonymous` bleibt verboten. Beanspruchen zwei Module denselben Weg, wird das zweite nicht eingehängt.
- Höchstens 60 Anfragen je Absender und Minute, danach 429. Anfragen dürfen höchstens 4 KB Inhalt haben.
- Antworten: `no-store`, `noindex`, kein Referrer, dieselbe strenge CSP wie die Webseite. Unbekanntes, Abgelaufenes und Geschütztes geben dieselbe
  Antwort, eine schlichte Seite „Diesen Link gibt es nicht oder nicht mehr.“ ohne Verweis auf die Toolbox.
- **Öffentlich machen geht nur mit Browser-Sitzung.** API-Tokens und KI-Agenten bekommen 403. Der Kern prüft das, nicht die Webseite.
- Ist der Besitzer gesperrt (`user disable`), sind seine öffentlichen Einträge nicht erreichbar, bis er wieder freigegeben ist. Dafür
  kann ein Modul den Kern fragen, ob ein Nutzer aktiv ist.
- Die Webseite erfährt `Share__Url` vom Kern, nur mit Login.
- `docs/authelia.md` beschreibt DNS, Zertifikat und den zweiten nginx-Block auf Port 8082, für den Proxy im Netz „host“ auch die `ports`-Zeile.
  Danach prüft man: `https://link.example.com/login` muss mit 404 antworten. Kommt die Anmeldung, zeigt der Block auf den falschen Port.

## D2: Secret Drop, Modul `secrets`, `/teilen`

Kommt vor D1, weil der Bereich „Teilen“ eine Seite unter seiner eigenen Adresse braucht.

```
Nachricht   [ mehrzeiliges Feld, bis 10.000 Zeichen      ]
Bezeichnung [ WLAN für Berta ]  steht unverschlüsselt in deiner Liste
Gültig      ( ) 1 Stunde  (•) 1 Tag  ( ) 7 Tage
[ ] Ohne Login erreichbar                      [ Link erstellen ]

https://link.example.com/s#Jq3…   [Kopieren]   Nur jetzt zu sehen.

Deine Nachrichten
WLAN für Berta    ohne Login   gelesen am 25.12., 14:32     [Löschen]
Router            mit Login    offen, noch 5 Stunden        [Löschen]
```

- **Verschlüsselt im Browser:** Ein zufälliger Schlüssel (128 Bit) steht nur im Link hinter `#`. Mit HKDF-SHA256 entstehen daraus eine Kennung und
  ein Schlüssel für AES-256-GCM. An die Toolbox gehen nur Kennung, Verschlüsseltes, Bezeichnung, Ablauf und der Schalter.
- Der Link enthält sonst nichts. So steht in keinem Log etwas, womit sich eine Nachricht öffnen oder verbrauchen lässt, und ein verstümmelter Link
  verbraucht sie auch nicht: Zu seiner Kennung gibt es nichts.
- **Öffnen:** Die Seite `/s` zeigt nur „Nachricht anzeigen“ und den Hinweis, dass das einmal geht. Erst der Klick holt den Inhalt. Erst
  vergibt die Datenbank die Nachricht in einem Schritt, dann liest und löscht die Toolbox die Datei. Bei zwei
  gleichzeitigen Klicks bekommt genau einer den Inhalt. Bricht dabei die Verbindung ab, ist die Nachricht weg.
- **Mit Login** zeigt der Link auf `https://toolbox.example.com/s#…`, lesen darf jeder Nutzer dieser Toolbox. Die leere Öffnen-Seite selbst ist
  dort ohne Login erreichbar, mit ihrem Skript und ihrem Stil unter `/s/`, sonst kommt nichts dazu: Eine Weiterleitung nähme den Schlüssel sonst bis zu
  Authelia mit. Sie gehört dem Kern, der sie an beiden Ports ausliefert, wenn das Modul aktiv ist. Die Seite hebt ihn in diesem
  Tab auf, nimmt ihn aus der Adresse und führt erst dann zur Anmeldung. Kommt man in einem anderen Tab zurück, öffnet man den Link noch einmal.
- Mit einem Link „mit Login“ gibt es unter der öffentlichen Adresse nichts, auch nicht mit der richtigen Kennung.
- Nach dem Lesen bleiben Bezeichnung und Zeitpunkt bis zum Ablauf in der Liste, danach löscht der Kern den Eintrag. Höchstens 100 Einträge je Nutzer.
- **Grenzen, die auf der Seite oder in der Doku stehen:** Wer den Link hat, kann lesen, auch wer ihn unterwegs abfängt. Die Sicherungen
  der Toolbox enthalten nur die Liste; wer ganz `/data` sichert, sichert ungelesene Inhalte verschlüsselt mit. Wer den
  Server kontrolliert, könnte die Seite selbst austauschen.
- **KI-Agenten:** `secrets_list` und `secrets_delete`. Anlegen und Lesen gibt es nicht, der Klartext ginge sonst durch das Modell.

## D1: Kurzlinks, Modul `links`, `/teilen/links`

```
Ziel     [ https://…                              ]
Name     [ sommerfest ]  leer: zufällig
Ablauf   [ nie v ]
[ ] Ohne Login erreichbar                      [ Link erstellen ]

link.example.com/sommerfest    → fotos.example.org/album/…   ohne Login          [Kopieren] [Ändern] [Löschen]
toolbox.example.com/links/k7m2p9x → wiki.example.org/…       mit Login, bis 1.2. [Kopieren] [Ändern] [Löschen]
```

- Ziel: vollständige Adresse mit `http` oder `https`, höchstens 2.000 Zeichen.
- Name: 3 bis 50 Zeichen aus `a-z`, `0-9` und `-`, Großschreibung egal, je Toolbox nur einmal. Ohne Angabe 7 zufällige Zeichen ohne verwechselbare.
- Ablauf: nie, 1 Tag, 7 Tage, 30 Tage oder ein Datum. Abgelaufene bleiben in der Liste und lassen sich verlängern.
- Ziel, Ablauf und Schalter lassen sich ändern, der Name nicht. Beim Umschalten ändert sich die Adresse, die Seite sagt das vorher.
- Ohne Login: `https://link.example.com/<name>`. Mit Login: `https://toolbox.example.com/links/<name>`, wer nicht angemeldet ist, kommt zur Anmeldung
  und danach ans Ziel. Diese Adresse gilt auch für öffentliche Links.
- Weitergeleitet wird mit 302, damit Änderungen sofort gelten. Das Ziel erfährt nicht, woher der Aufruf kam.
- Hinweis am Schalter: Ein selbst gewählter Name lässt sich erraten.
- Höchstens 1.000 Links je Nutzer.
- Für `/links/<name>` erlaubt der Kern Modulen Seitenrouten unter `/<id>` außerhalb von `/api`, immer mit Browser-Sitzung. IDs, die
  dabei mit einem Bereich der Webseite oder einem Weg des Kerns zusammenstoßen, lehnt er für solche Routen ab.
- **KI-Agenten:** `links_list`, `links_create`, `links_delete`. Angelegt wird immer mit Login.
  Das Ergebnis nennt den Weg `/links/<name>`, denn ihre normale Adresse kennt die Toolbox nicht.

## Fertig, wenn

1. Ein Test geht alle Routen des Kerns und der Module durch: An Port 8082 antwortet jede außer den angemeldeten mit 404, auch mit gültigem Cookie
   oder Token und mit jedem Host, etwa dem der Toolbox.
2. Anfragen, Datenbank und Datei nach dem Anlegen einer Nachricht enthalten weder Klartext noch Schlüssel. Beim Weg über die Anmeldung kommt der
   Schlüssel in keiner Adresse an, die der Browser danach aufruft.
3. Zwanzig gleichzeitige Öffnungen ergeben genau einen Inhalt. Danach ist die Datei weg, und eine zurückgespielte Sicherung macht nichts
   Gelesenes wieder lesbar.
4. Geschützt, unbekannt und abgelaufen sind unter der öffentlichen Adresse nicht zu unterscheiden.
5. Ohne `Share__Url` ist nichts öffentlich, und eine vorhandene Installation läuft nach dem Update unverändert. Ausnahme, steht in der
   PR-Beschreibung: Wer schon ein eigenes Modul `links` oder `secrets` hat, muss es vorher umbenennen, sonst startet die Toolbox nicht.
6. Seiten bei 1280 und 390 px und nur mit der Tastatur geprüft, ganze Suite grün.

## Umfang

Drei PRs nacheinander in einer Session: D0, D2, D1. Neue Tabellen haben nur die beiden Module.
