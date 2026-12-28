# KI-Agenten anbinden

Die Toolbox ist ein MCP-Server mit einer Adresse für alle Module: `/mcp`. Darüber lesen und schreiben lokale Agenten
wie Claude Code. Welche Module ein Agent sieht, steht in seinem Token, und nie mehr, als sein Nutzer selbst benutzen darf.

Dafür müssen **drei Dinge zugleich** stimmen:

1. Die Anfrage kommt direkt am MCP-Port an (8081), nicht über einen Proxy.
2. Der Rechner steht in `Mcp__AllowedNetworks`.
3. Der Agent hat ein Token für KI-Agenten.

## 1. Port einschalten

In `compose.yml`, danach `docker compose up -d`:

```yaml
ports:
  - "<lan-ip-des-servers>:8081:8081"
environment:
  Mcp__AllowedNetworks__0: "192.168.1.20"      # ein Rechner
  # Mcp__AllowedNetworks__1: "192.168.5.0/24"  # oder ein ganzes Netz
```

- **Den Port nie in nginx, einen Cloudflare-Tunnel oder den Router eintragen.** Anfragen mit Kopfzeilen eines
  Proxys lehnt die Toolbox zwar ab, aber ein Proxy muss keine setzen.
- Die Verbindung ist http ohne Verschlüsselung. Wer im Heimnetz mitliest, sieht Token und Inhalte.
- Steht in `compose.yml` schon ein Block `ports`, gehört die Zeile dort hinein. Ein zweiter Block ist ein Fehler.
- Hat der Container eine eigene LAN-Adresse (auf Unraid `br0`), entfällt `ports`. Der Port ist dann unter dieser
  Adresse erreichbar.
- Ohne Eintrag in `Mcp__AllowedNetworks` bleibt der Port zu.

## 2. Prüfen, welche Adresse die Toolbox sieht

Je nach Docker-Netz kommt statt der Adresse des Rechners die des **Docker-Gateways** an, etwa `172.18.0.1`. Vom Rechner
mit dem Agenten aus:

```bash
curl -i -X POST http://<lan-ip-des-servers>:8081/mcp
```

- **401:** Die Adresse ist erlaubt, es fehlt nur das Token. Weiter mit Schritt 3.
- **403:** Die Adresse, die ankam, steht im Log: `docker logs toolbox 2>&1 | grep 'MCP request'`

**Achtung:** Steht dort die Gateway-Adresse, diese **nicht** eintragen. Dahinter verbirgt sich jeder, der den Port
erreicht, und die Liste wäre wirkungslos. Dann stattdessen dem Container eine eigene LAN-Adresse geben.

Zur Gegenprobe denselben Befehl von einem Rechner ausführen, der nicht in der Liste steht: Es muss 403 kommen.

## 3. Token erstellen und Agent verbinden

Auf der Webseite unter „Tokens“ **KI-Agent** wählen, dazu „Nur lesen“ oder „Lesen und schreiben“ und die Module. Mit
„Nur lesen“ sieht der Agent die ändernden Werkzeuge nicht.

Claude Code einmal verbinden, mit dem Token in `TBX_TOKEN`:

```bash
claude mcp add --transport http toolbox http://<lan-ip-des-servers>:8081/mcp --header "Authorization: Bearer $TBX_TOKEN"
```

`claude mcp list` zeigt danach `Connected`. Andere Agenten brauchen dieselbe Adresse, den Transport „Streamable HTTP“
und dieselbe Kopfzeile.

Kommt später ein Modul dazu, bleibt die Adresse gleich. Der Agent braucht nur ein neues Token, das auch dieses Modul
nennt. Ein Token je Agent mit nur den nötigen Modulen hält seine Werkzeugliste kurz.

Das Token gilt nur am MCP-Port, an der normalen API kommt 401. Umgekehrt genauso.

Die Module Bilder und Dokumente nennen Agenten nur Formate und Grenzen (`bilder_formats`, `dokumente_formats`).
Bilder konvertieren oder Dokumente bearbeiten können sie nicht, sonst ginge jede Datei durch das Modell an den
KI-Anbieter. Aus demselben Grund können Agenten abgelegte Dateien nur auflisten und löschen (`dateien_list`,
`dateien_delete`), nicht lesen.

QR-Codes können sie erstellen (`generatoren_qr`). Bei einem Code für das WLAN geht dabei auch das Passwort an den KI-Anbieter. Wer das nicht
will, erstellt ihn auf der Webseite.

## Was zu bedenken ist

- **Was ein Agent liest, geht an seinen KI-Anbieter.** Passwörter gehören nicht in Snippets.
- In einem Snippet kann Text stehen, der einen Agenten zu etwas verleiten soll. Mit „Nur lesen“ kann er in der Toolbox
  dabei nichts ändern.

## Wenn es nicht klappt

| Antwort | Ursache |
|---|---|
| keine Verbindung | `Mcp__AllowedNetworks` fehlt, `ports` fehlt oder die LAN-Adresse stimmt nicht |
| 401 | Token fehlt, ist abgelaufen, widerrufen oder für „Skript oder App“ |
| 403, Log: `address is not in Mcp:AllowedNetworks` | siehe Schritt 2 |
| 403, Log: `forwarded by a proxy` | der Agent geht über einen Proxy statt direkt an den Port |
| 404 | der normale Port statt 8081 oder die alte Adresse `/api/<id>/mcp`: Agent mit `/mcp` neu eintragen, das Token gilt weiter |
| verbunden, aber Werkzeuge fehlen | das Token nennt das Modul nicht, hat nur Leserecht, oder das Modul ist nicht aktiv, abgeschaltet oder für den Nutzer nicht freigegeben |
| 429 | zu viele falsche Tokens von dieser Adresse, kurz warten |
| Container startet nicht, Log nennt `Mcp:…` | ungültige Adresse, `/0` oder ein schon benutzter Port |
