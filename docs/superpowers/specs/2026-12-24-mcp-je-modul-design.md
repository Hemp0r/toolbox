# Toolbox: MCP für alle Module, nur im eigenen Netz

Stand: 2026-12-24 · Status: umgesetzt

**Geändert am 2026-12-24:** Zuerst hatte jedes Modul eine eigene Adresse (`/api/<id>/mcp`). Jetzt ist der Kern ein
gemeinsamer MCP-Server unter `/mcp`, und Module hängen nur Werkzeuge ein. So trägt man einen Agenten einmal ein, und
neue Module kommen ohne neue Adresse dazu. Der Plan daneben beschreibt noch den ersten Stand.

Mit **[Vorschlag]** markierte Punkte kamen als Vorschlag und sind mit freigegeben.

## Zweck

KI-Agenten sollen jedes Modul der Toolbox selbst benutzen können, lesend oder schreibend. Gemeint sind
lokale Agenten wie Claude Code auf Rechnern im eigenen Netz. Das Token
sagt, für welchen Nutzer ein Agent handelt und was er darf; die IP-Whitelist, von wo aus er es darf.

**Nicht dabei:** Zugriff von außen, OAuth und damit claude.ai im Web oder am Handy, MCP für den Kern
(Tokens, Nutzer), MCP-Prompts und -Resources, Rechte je Werkzeug oder je Snippet.

**Darf nicht passieren:**

- Eine Anfrage über den Reverse Proxy oder Cloudflare erreicht MCP, auch nicht bei falsch eingestelltem Proxy.
- Ein kopiertes Agenten-Token funktioniert von außen, an MCP oder an der normalen API.
- Ein Agent mit Leserecht ändert etwas.
- Ein Modul erscheint ohne MCP, ohne dass es jemand merkt.

**Unverändert bleiben** die normale API, die Desktop-App und alle bestehenden Tokens.

## Ansätze

Werkzeuge:

| Ansatz | Vorteil | Nachteil |
|---|---|---|
| **Module beschreiben ihre Werkzeuge, der Kern stellt sie bereit** (gewählt) | Zugang, Rechte und Protokoll einmal im Kern | je Modul etwas Code, der Modulvertrag ändert sich |
| automatisch aus den API-Routen erzeugen | kein Code je Modul | Namen und Beschreibungen taugen wenig für Agenten |
| jedes Modul mit eigenem MCP-Server | Kern bleibt unverändert | das MCP-Paket registriert einen Hintergrunddienst, den der Kern bei Modulen ablehnt |

Weg von außen schließen:

| Ansatz | Vorteil | Nachteil |
|---|---|---|
| **Eigener Port nur für MCP** (Vorschlag) | nginx leitet nur an 8080 weiter und kommt gar nicht hin | ein weiterer Port im Heimnetz, ohne HTTPS |
| gleicher Port, Whitelist auf die weitergeleitete Adresse | kein neuer Port | hängt an der richtigen Proxy-Einstellung; ein Fehler dort öffnet MCP nach außen |

## Zugang

Alles auf dem MCP-Port wird in dieser Reihenfolge geprüft:

1. **Kein Umweg:** Trägt die Anfrage Kopfzeilen eines Proxys (`X-Forwarded-*`, `X-Real-IP`, `Forwarded`, `Via`,
   `CF-*`), kommt 403, auch von erlaubten Adressen.
2. **Whitelist:** Steht die Adresse der Verbindung nicht darin, kommt 403. Adressen aus Kopfzeilen zählen nie.
3. **Token:** Ohne gültiges Agenten-Token kommt 401. Sperre des Nutzers, Ablauf und Limit für Fehlversuche gelten wie
   bei der API. Von Modulen, die das Token nicht nennt, sieht der Agent keine Werkzeuge.

Ablehnungen aus 1 und 2 stehen mit Adresse und Grund im Log. Der MCP-Port kennt nur `/mcp`, alles andere ist
dort 404. Umgekehrt gibt es diese Adresse auf dem normalen Port nicht. Eine Browser-Sitzung gilt auf dem MCP-Port nicht.

## Einstellungen

```yaml
ports:
  - "<lan-ip-des-servers>:8081:8081"
environment:
  Mcp__AllowedNetworks__0: "192.168.1.0/24"
  # Mcp__Port: "8081"
```

- Ohne Eintrag ist MCP aus, und der Port wird nicht geöffnet.
- Erlaubt sind Adressen und Netze, IPv4 und IPv6. `/0`, ungültige Netze und ein Port, der schon benutzt wird, brechen
  den Start mit klarer Meldung ab.

## Tokens

Ein Token ist entweder für die API oder für Agenten, nie für beides. **[Vorschlag]**

| | API-Token (wie bisher) | Agenten-Token (neu) |
|---|---|---|
| für | Skripte, Desktop-App | KI-Agenten |
| gilt an | normale API | nur MCP-Port, also nur von erlaubten Adressen |
| Recht | lesen und schreiben | „Nur lesen“ (Vorgabe) oder „Lesen und schreiben“ |

- Am jeweils anderen Ort kommt 401. So nützt ein kopiertes Agenten-Token von außen nichts.
- Bestehende Tokens und die der Desktop-App sind API-Tokens. Fehlt die Angabe bei `POST /api/tokens`, entsteht ein
  API-Token.

## Seite „Tokens“

- Beim Erstellen wählt man, wofür das Token ist: „Skript oder App“ (Vorgabe) oder „KI-Agent“. Bei „KI-Agent“ kommt das
  Recht dazu. Zur Wahl stehen alle aktiven Module.
- Nach dem Erstellen eines Agenten-Tokens stehen Port und Pfad darunter. Die Adresse des Servers im Heimnetz
  kennt die Seite nicht. Ist MCP aus, sagt sie das.
- Die Liste zeigt je Token Module, bei Agenten auch „KI-Agent“ und das Recht.

```
Neues Token
Name [ Claude Code      ]   Gültig [ 90 Tage v ]
Für     ( ) Skript oder App   (o) KI-Agent
Recht   (o) Nur lesen   ( ) Lesen und schreiben
Module  [x] Snippets
[ Token erstellen ]
```

## Bewusst akzeptiert

- Die Verbindung im Heimnetz ist unverschlüsselt, das Token also dort mitlesbar. Es gilt aber nur an MCP und nur von
  erlaubten Adressen.
- Was ein Agent liest, geht an seinen KI-Anbieter.
- Je nach Docker-Netz sieht die Toolbox statt des Rechners die Gateway-Adresse. Die darf nicht in die Whitelist,
  sonst gilt sie für alle dahinter; dann schützt nur noch das Token. Die Anleitung zeigt, wie man das prüft.

## MCP-Endpunkt

- Eine Adresse für alle Module: `/mcp` (Streamable HTTP, ohne Sitzungszustand). Der Agent sieht die Werkzeuge der
  aktiven Module, die sein Token nennt.
- Mit Leserecht fehlen die Schreibwerkzeuge in der Liste, und ein Aufruf trotzdem scheitert.
- Der Server gehört dem Kern. Module bringen nur Werkzeuge mit.

## Modulvertrag

`IModule` bekommt eine dritte Methode, `MapTools`. Darin meldet das Modul seine Werkzeuge an, getrennt nach Lesen und
Schreiben, jeweils mit Name, Beschreibung und Handler. Dienste kommen in den Handler wie bei den Routen.

- Pflicht: mindestens ein Werkzeug. Sonst wird das Modul mit Fehlermeldung übersprungen. Schon gebaute fremde Module
  müssen angepasst und neu gebaut werden.
- Werkzeugnamen beginnen mit der Modul-ID, z. B. `snippets_list`, und sind damit über alle Module eindeutig.
- Module sehen das MCP-Paket nicht, nur den Vertrag.
- Fehler gehen als lesbarer Text an den Agenten. Unerwartete Fehler nennen keine Details.
- Inhalte stehen nie im Log.

## Werkzeuge für Snippets

| Werkzeug | Recht | Zweck |
|---|---|---|
| `snippets_list` | lesen | Liste mit Vorschau, neueste zuerst, seitenweise |
| `snippets_get` | lesen | ein Snippet mit ganzem Inhalt |
| `snippets_latest` | lesen | das neueste Snippet mit ganzem Inhalt |
| `snippets_create` | schreiben | anlegen, mit optionalem Titel, Ablauf oder Pin |
| `snippets_update` | schreiben | Titel, Ablauf oder Pin ändern |
| `snippets_delete` | schreiben | löschen, als zerstörend gekennzeichnet |

Routen und Werkzeuge benutzen dieselbe Logik. Prüfungen, Grenzen (1 MiB, 1.000 Snippets, 100 MiB) und Meldungen
gelten deshalb gleich.

## Neue Module

Anleitung, Skill und Skript `neues-modul` erzeugen MCP-Werkzeuge samt Tests mit.

## Fertig, wenn

1. Claude Code von einer erlaubten Adresse mit Agenten-Token Snippets auflistet, liest und anlegt.
2. Ein Agent mit Leserecht nichts ändern kann.
3. Fremde Adressen und weitergeleitete Anfragen 403 bekommen, auch mit gültigem Token und wenn die Proxy-Einstellung fehlt.
   Ein Agenten-Token gilt an der normalen API nicht, ein API-Token nicht an MCP.
4. MCP auf dem normalen Port nicht erreichbar ist und auf dem MCP-Port nichts anderes.
5. Ein Agent nur die Snippets seines Nutzers sieht und ein gesperrter Nutzer sofort ausgesperrt ist.
6. Bestehende Tokens und die Desktop-App unverändert funktionieren.
7. Ein Modul ohne Werkzeuge übersprungen wird und die übrigen laufen.
8. Ein mit dem Skript erzeugtes Modul sofort funktionierende Werkzeuge am gemeinsamen MCP-Server hat.

2 bis 8 decken automatisierte Tests ab, 1 wird zusätzlich von Hand geprüft.

## Bleibt der Umsetzung überlassen

Genaue Signaturen, Form der Werkzeug-Antworten und Texte der Beschreibungen. Das MCP-Paket ist
`ModelContextProtocol.AspNetCore`, aktuell 2.5.0, nur im Kern.
