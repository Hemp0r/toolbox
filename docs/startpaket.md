# Startpaket: Toolbox mit Authelia und Caddy

Für einen Server, auf dem weder Authelia noch ein Reverse Proxy läuft. Das Startpaket bringt alles in einer
`compose.yml` mit: die Toolbox, [Authelia](https://www.authelia.com) für die Anmeldung und
[Caddy](https://caddyserver.com) für HTTPS mit Zertifikaten von Let's Encrypt.

Wer schon Authelia und einen Reverse Proxy hat, nimmt [diese Anleitung](authelia.md).

## Voraussetzungen

- Ein Server mit `linux/amd64`, Docker und Docker Compose.
- Eine öffentliche Domain. Ein Name wie `meinname.duckdns.org` geht auch.
- `toolbox.<domain>` und `auth.<domain>` zeigen im DNS auf den Server.
- Die Ports **80 und 443** sind aus dem Internet erreichbar und auf dem Server frei. Auf Unraid belegt sie meist
  die eigene Weboberfläche, sie muss dann zuerst auf andere Ports umziehen.

## Einrichten

In einem leeren Ordner auf einer **lokalen Platte**, nicht auf einer Netzwerkfreigabe:

```bash
curl -fLO https://raw.githubusercontent.com/Hemp0r/toolbox/main/startpaket/compose.yml
```

```bash
docker compose run --rm einrichten
```

Der zweite Befehl fragt Domain, Benutzername und Passwort ab und erzeugt alle Schlüssel. Am Ende zeigt er den
Schlüssel für den zweiten Faktor. Den in eine Authenticator-App eintippen oder `zweiter-faktor.png` scannen und
die Datei danach **löschen**.

```bash
docker compose up -d
```

Nach etwa einer Minute `https://toolbox.<domain>` öffnen und anmelden. Beim ersten Mal fragt Authelia, ob die
Toolbox zugreifen darf. Danach öffnet sich die Einrichtung der Toolbox: Damit wirst du Admin und legst fest, wer welche
Module benutzen darf. Melde dich deshalb an, **bevor** du weitere Nutzer anlegst.

`einrichten` überschreibt nie etwas. Ist alles schon eingerichtet, sagt der Befehl das und ändert nichts.

## Was wo liegt

| Pfad | Inhalt |
|---|---|
| `.env` | die Domain |
| `daten/toolbox` | Datenbank, Sicherungen und abgelegte Dateien der Toolbox |
| `daten/authelia` | Konfiguration, Nutzer und Datenbank von Authelia |
| `daten/caddy` | Zertifikate |
| `daten/toolbox_client_secret` | Secret, mit dem sich die Toolbox bei Authelia ausweist |

`daten` enthält Geheimnisse: nicht weitergeben und nicht in ein Git-Repository legen. Die Dateien gehören den
Containern, zum Ansehen und Ändern braucht man `sudo`.

## Weitere Nutzer

Ein Passwort hashen, der Befehl fragt es verdeckt ab:

```bash
docker compose exec authelia authelia crypto hash generate argon2
```

Den Nutzer mit dem Text hinter `Digest:` in `daten/authelia/users.yml` ergänzen. Authelia übernimmt die Datei von
selbst:

```yaml
  'berta':
    displayname: 'Berta'
    password: '<Text hinter Digest>'
    email: 'berta@example.com'
    groups: ['familie']
```

Gruppen sind freiwillig. Auf der Webseite unter „Module“ lässt sich ein Modul für eine ganze Gruppe freigeben. Die Toolbox
erfährt sie bei der Anmeldung, mehr dazu in [authelia.md](authelia.md#admins-und-gruppen).

Dann den zweiten Faktor anlegen. Die Ausgabe enthält hinter `secret=` den Schlüssel für die App:

```bash
docker compose exec authelia authelia storage user totp generate berta --config /daten/configuration.yml
```

Hat jemand sein Handy verloren, legt derselbe Befehl mit `--force` einen neuen Schlüssel an, der alte gilt dann
nicht mehr. Das Sperren von Nutzern beschreibt [authelia.md](authelia.md#nutzer-sperren).

## Nachrichten und E-Mail

Weitere Geräte wie einen Sicherheitsschlüssel fügt man unter `https://auth.<domain>/settings` hinzu, wenn man mit
zweitem Faktor angemeldet ist. „Passwort vergessen“ ist abgeschaltet, weil dafür ein Mailserver nötig ist. Ein
neues Passwort trägt man wie oben als Hash in `users.yml` ein.

Falls Authelia doch eine Nachricht verschickt, landet sie in `daten/authelia/nachrichten.txt`. Wer einen Mailserver
hat, ersetzt in `daten/authelia/configuration.yml` den Block `notifier` durch
[SMTP](https://www.authelia.com/configuration/notifications/smtp/), setzt bei `password_reset` den Wert `disable`
auf `false` und startet Authelia neu: `docker compose restart authelia`.

## Updates

```bash
docker compose pull
```

```bash
docker compose up -d
```

Authelia und Caddy bekommen so Fehlerkorrekturen, bleiben aber bei der geprüften Version 4.39 und 2.11. Neuere
kommen mit einer neuen `compose.yml` aus diesem Repository: herunterladen, die alte ersetzen und beide Befehle
ausführen. `.env` und `daten` bleiben. Die neue Datei schaltet auch die Gruppen ein, Authelia fragt dann einmal neu, ob die
Toolbox zugreifen darf.

## Sicherung

`.env` und den ganzen Ordner `daten` sichern, am besten kurz angehalten:

```bash
docker compose stop
```

```bash
sudo tar czf ../toolbox-sicherung.tar.gz .env compose.yml daten
```

```bash
docker compose start
```

**Ohne `daten/authelia` sind die Konten verloren:** Authelia vergibt dann neue Kennungen, und die Nutzer sehen ihre
alten Snippets nicht mehr.

## Wenn etwas nicht klappt

| Meldung | Ursache |
|---|---|
| `service "einrichten" didn't complete successfully` | noch nicht eingerichtet; den Grund zeigt `docker compose logs einrichten` |
| `port is already allocated`, `address already in use` | Port 80 oder 443 ist belegt, etwa durch einen anderen Webserver |
| `Pool overlaps with other one on this address space` | das Docker-Netz ist belegt: in `.env` ein anderes eintragen, z. B. `TOOLBOX_SUBNETZ=172.30.94.0/24` |
| Browser meldet einen Zertifikatsfehler | `docker compose logs caddy`: meist zeigt das DNS nicht auf den Server, oder Port 80 und 443 sind von außen zu |
| Browser erreicht die Seite nur unterwegs, nicht zu Hause | der Router leitet die eigene öffentliche Adresse nicht zurück (NAT-Loopback); im DNS zu Hause beide Namen auf den Server zeigen lassen |
| `/login` antwortet mit 503 | siehe [authelia.md](authelia.md#wenn-die-anmeldung-nicht-klappt) |
| Anmeldung lehnt richtige Codes ab | die Uhr des Servers oder des Handys geht falsch |

**Öffentliche Links:** Eine Adresse, unter der Einträge ohne Anmeldung erreichbar sind, richtet das Startpaket nicht
ein.

**KI-Agenten:** Der Port 8081 ist im Startpaket zu und gehört nie in Caddy. Wie man ihn im eigenen Netz öffnet,
steht in [mcp.md](mcp.md).
