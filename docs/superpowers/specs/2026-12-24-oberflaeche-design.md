# Toolbox: Webseite und Desktop-App

Stand: 2026-12-24 · Status: umgesetzt, Windows nur gebaut · Mockup: https://claude.ai/artifact/JuHJtkFJBDhPRfNnQVeAXk

## Zweck

Text ohne `curl` von einem Rechner zum anderen bringen. Die Webseite kann alles, die Desktop-App
nur das Schnelle: Zwischenablage senden, Snippet holen.

**Nicht dabei:** Suche, eigenes Ablaufdatum, automatisches Mitlesen der Zwischenablage, Dateien,
automatische Updates der App, signierte Installationspakete.

## Ansätze

| Thema | Gewählt | Verworfen |
|---|---|---|
| Desktop | kleine App in der Menüleiste mit Tastenkürzeln | nur die Webseite als App installieren: kann keine globalen Tastenkürzel |
| Webseite | Blazor WebAssembly, ausgeliefert von der Toolbox selbst: C#, ein Container, ein Login | eigener Webserver: zweiter Login und Freigaben zwischen Adressen |
| App | Avalonia: C#, Mac, Windows und Linux | MAUI: kein Linux; Electron: groß, kein C# |

## Webseite

- Zwei Seiten: Snippets (`/`) und Tokens (`/tokens`). Aussehen und Texte wie im Mockup, auch am Handy.
- Alles nur mit Browser-Sitzung, auch Skripte und Stile. Ohne Sitzung geht es zum Login und danach
  zurück. Nach dem Login ist `/` die Startseite, `/docs` bleibt erreichbar.
- Läuft die Sitzung ab, führt die nächste Aktion zum Login. Ein noch nicht gespeicherter Text bleibt erhalten.
- „Kopieren“ holt immer den ganzen Inhalt, nicht nur die Vorschau.
- Mehr als 50 Snippets: „Mehr laden“.
- Fehler stehen dort, wo sie auftreten, mit dem Text der API.
- Strenge Content Security Policy ohne `unsafe-inline` und `unsafe-eval`, nicht einbettbar, nichts von
  fremden Hosts, auch keine Schriften.
- Antworten mit Sitzungs-Cookie dürfen in keinem gemeinsamen Cache (Cloudflare) landen.

## Desktop-App

- Symbol in der Menüleiste oder im Infobereich, kein Fenster im Dock.
- Ein Klick öffnet das Fenster aus dem Mockup: senden, neuestes holen, die letzten 5 Snippets.
- Tastenkürzel auf Mac und Windows, voreingestellt Ctrl+Alt+C (senden) und Ctrl+Alt+V (holen), änderbar.
  Unter Linux gibt es keinen einheitlichen Weg; dort ruft man `toolbox-desktop send` oder
  `toolbox-desktop latest` über die Tastenkürzel des Systems auf.
- Jede Aktion meldet Erfolg oder Fehler in einem kleinen Hinweis, der von selbst verschwindet.
  Nur das Ergebnis einer Anmeldung und der Hinweis auf ein Token, das zu widerrufen ist, bleiben stehen,
  bis man sie schließt.
- Sie lädt nie von selbst etwas hoch. Nur Text, sonst ein Hinweis.
- Einrichtung über den Browser: Adresse eintragen, „Im Browser anmelden“, dort „Verbinden“ bestätigen.
  Ein Token von Hand einzutragen bleibt als zweiter Weg.
- Das Token braucht nur das Modul `snippets` und liegt im
  Schlüsselbund (Mac), in der Anmeldeinformationsverwaltung (Windows) oder im Secret Service (Linux),
  nie in einer Datei, einem Log oder auf einer Befehlszeile.
- Nur `https`-Adressen, `http` nur für `localhost`. Weiterleitungen werden nicht verfolgt, damit das
  Token nie an einen anderen Host geht.
- Optional beim Anmelden am Rechner starten.

## Verbinden über den Browser

Ablauf wie bei OAuth für native Apps (RFC 8252). In der Adresse steht nie das Token, nur ein Einmalcode.

1. Die App lauscht auf `127.0.0.1` und öffnet `/connect` mit Port, `state`, PKCE-Challenge und Rechnername.
2. Die Seite verlangt eine Sitzung und fragt „Desktop-App auf <Name> verbinden?“. Ohne Klick passiert nichts.
3. `POST /api/connect` (nur Sitzung) liefert den Code, der Browser bringt ihn zu `127.0.0.1`.
4. Die App tauscht ihn über `POST /api/connect/token` gegen ein Token.

- Ziel ist immer `127.0.0.1`. Der Code gilt 60 Sekunden und genau einmal, nur mit dem passenden PKCE-Verifier.
- Die zweite Route ist ohne Anmeldung erreichbar. Fehlversuche zählen im Limit für Token-Anmeldungen.
- Gesperrte Nutzer und inzwischen beendete Sitzungen bekommen kein Token.
- Das Token gilt nur für `snippets`, 90 Tage, und steht als „Desktop-App (<Name>)“ unter Tokens.

## Fertig, wenn

1. Im Browser: anmelden, Text speichern, kopieren, benennen, anpinnen, löschen, Token anlegen und widerrufen.
2. Auf dem Mac: App über den Browser verbinden, Text per Tastenkürzel senden und auf einem zweiten Gerät holen.
3. Ohne Sitzung ist nichts von der Webseite abrufbar, und die bestehenden Tests bleiben grün.

Windows und Linux werden gebaut und so weit geprüft, wie es von einem Mac aus geht. Was dort nicht
ausprobiert ist, steht in der Anleitung.
