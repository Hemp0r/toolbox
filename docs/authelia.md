# Toolbox mit Authelia betreiben

Geprüft mit Authelia 4.39.28.

## Voraussetzungen

- Authelia ist per **https** erreichbar. Mit http startet die Toolbox nicht.
- Browser und Toolbox-Container erreichen Authelia unter **derselben** Adresse. Für die
  Anmeldung von unterwegs muss diese Adresse auch von außen erreichbar sein.
- Der Container vertraut dem Zertifikat. Bei einer eigenen CA die CA-Datei einbinden und
  `SSL_CERT_FILE` auf sie setzen.

Im Folgenden steht `toolbox.example.com` für die Toolbox und `auth.example.com` für Authelia.

## 1. Client-Secret erzeugen

```bash
docker run --rm authelia/authelia:latest authelia crypto hash generate pbkdf2 \
  --variant sha512 --random --random.length 72 --random.charset rfc3986
```

Die Ausgabe hat zwei Zeilen:

- `Random Password` ist das Secret. Es gehört in die Datei für die Toolbox.
- `Digest` ist der Hash. Er gehört in die Authelia-Konfiguration.

## 2. Client in Authelia eintragen

Unter `identity_providers.oidc.clients`:

```yaml
identity_providers:
  oidc:
    clients:
      - client_id: 'toolbox'
        client_name: 'Toolbox'
        client_secret: '<Digest aus Schritt 1>'
        redirect_uris:
          - 'https://toolbox.example.com/signin-oidc'
        authorization_policy: 'two_factor'
        require_pkce: true
        pkce_challenge_method: 'S256'
        token_endpoint_auth_method: 'client_secret_post'
```

Bietet Authelia noch gar kein OpenID Connect an, braucht derselbe Block zusätzlich einen
Schlüssel zum Signieren und ein HMAC-Secret:

```yaml
identity_providers:
  oidc:
    hmac_secret: '<zufällige Zeichenkette>'
    jwks:
      - key: |
          -----BEGIN PRIVATE KEY-----
          <Inhalt von private.pem>
          -----END PRIVATE KEY-----
    clients:
      # wie oben
```

```bash
# HMAC-Secret
docker run --rm authelia/authelia:latest authelia crypto rand --length 64 --charset alphanumeric
# Schlüsselpaar, erzeugt private.pem und public.pem im aktuellen Ordner
docker run --rm -v "$PWD:/keys" authelia/authelia:latest authelia crypto pair rsa generate --directory /keys
```

Danach Authelia neu starten. Den zweiten Faktor (TOTP) richtet jeder Nutzer im
Authelia-Portal ein. Bei der Anmeldung fragt Authelia, ob die Toolbox zugreifen darf.

## 3. Ordner auf Unraid vorbereiten

Der Datenordner muss auf einer **lokalen Platte** liegen, nicht auf einer Netzwerkfreigabe,
sonst kann die SQLite-Datenbank beschädigt werden. Am besten direkt auf dem Cache-Pool.

```bash
mkdir -p /mnt/cache/appdata/toolbox/data
# Secret aus Schritt 1 ablegen: Befehl ausführen, Secret einfügen, Enter. So landet es
# nicht in der Shell-Historie.
read -rs SECRET && printf '%s' "$SECRET" > /mnt/cache/appdata/toolbox/client_secret; unset SECRET
chown -R 99:100 /mnt/cache/appdata/toolbox
chmod 400 /mnt/cache/appdata/toolbox/client_secret
```

`99:100` ist `nobody:users`, dazu gehört `user: "99:100"` in der Compose-Datei. Ohne diese
Zeile läuft der Container als Benutzer 1654, dann muss der Ordner 1654 gehören.

Passen die Rechte nicht, bricht der Start ab und das Log nennt Pfad und Benutzer-ID.

In `/data` liegen Datenbank, Sicherungen und die Schlüssel der Sitzungs-Cookies, alles
unverschlüsselt. Den Ordner entsprechend schützen.

## 4. Netz für den Reverse Proxy

Die Toolbox braucht ein **selbst angelegtes** Docker-Netz. Welcher Weg dorthin passt, hängt
davon ab, in welchem Netz der Proxy heute ist. Zuerst nachsehen, das ändert nichts:

```bash
docker inspect <proxy-container> --format '{{range $name, $net := .NetworkSettings.Networks}}{{println $name}}{{end}}' \
  | xargs -n1 docker network inspect --format '{{.Name}} {{.Driver}}'
```

Dann **genau einen** Weg gehen, bei mehreren Zeilen den ersten passenden:

| Ausgabe | Weg |
|---|---|
| ein Name außer `bridge`, dahinter `bridge` | A: eigenes Netz |
| `bridge bridge` | B: Standardnetz |
| `host host`, oder der Proxy ist kein Container | C: Netz des Servers |
| dahinter `macvlan` oder `ipvlan` (auf Unraid etwa `br0`) | D: eigene LAN-Adresse |

**A: eigenes Netz.** Nichts anlegen und am Proxy nichts ändern. Der Name aus der Ausgabe ist
`<docker-netz-des-proxys>` in `compose.example.yml`.

**B: Standardnetz `bridge`.** Dort findet der Proxy die Toolbox nicht unter ihrem Namen.

```bash
docker network create proxynet
docker network connect proxynet <proxy-container>
```

Das startet den Proxy nicht neu, geht aber verloren, wenn er neu erstellt wird, etwa bei
einem Update. Dauerhaft ist, `proxynet` in den Einstellungen des Containers als sein Netz zu
wählen (in Unraid vermutlich „Network Type“ in der Vorlage).
**Achtung:** Das erstellt den Proxy neu, alle Seiten dahinter sind solange weg.

**C: Netz `host` oder kein Container.** Nur das Netz anlegen, **nichts** daran anhängen:

```bash
docker network create proxynet
```

In `compose.yml` die beiden `ports`-Zeilen einkommentieren. Der Proxy leitet an
`http://127.0.0.1:8080` weiter. Die Toolbox sieht ihn unter der Gateway-Adresse von
`proxynet`, nicht unter `127.0.0.1`; die liegt im Subnetz unten.

**D: eigene LAN-Adresse.** Das Netz des Proxys **nicht wechseln**, sonst verliert er seine
Adresse und alle Seiten dahinter fallen aus. `proxynet` kommt zusätzlich dazu:

```bash
docker exec <proxy-container> ip route | grep default    # merken
docker network create proxynet
docker network connect proxynet <proxy-container>
docker exec <proxy-container> ip route | grep default    # muss gleich geblieben sein
```

Hat sich die Zeile geändert, geht der Verkehr des Proxys jetzt über das falsche Netz. Sofort
zurücknehmen und mit Vorrang für das LAN neu anhängen (ab Docker 28):

```bash
docker network disconnect proxynet <proxy-container>
docker network connect --gw-priority=-1 proxynet <proxy-container>
```

Nach **jedem Neuerstellen** des Proxys, etwa bei einem Update, ist `proxynet` wieder weg und
der `connect`-Befehl muss erneut laufen.

**Für alle Wege:** Das Subnetz des Netzes auslesen, bei A mit dessen Namen statt `proxynet`.
Jede ausgegebene Zeile ist ein Eintrag für `Proxy__KnownNetworks`:

```bash
docker network inspect proxynet --format '{{range .IPAM.Config}}{{println .Subnet}}{{end}}'
```

Auf Unraid überstehen selbst angelegte Netze einen Neustart vermutlich nur, wenn unter
Settings > Docker „Preserve user defined networks“ eingeschaltet ist. **Achtung:** Zum Ändern
der Docker-Einstellungen werden alle Container angehalten.

## 5. Container starten

`compose.example.yml` nach `compose.yml` kopieren, alle `<...>` ersetzen und starten:

```bash
docker compose up -d --build
```

Wer das Image auf einem anderen Rechner baut, gibt für Unraid die Plattform an:
`docker build --platform linux/amd64 -t toolbox .`

| Einstellung | Bedeutung |
|---|---|
| `Auth__Authority` | Adresse von Authelia, mit https |
| `Auth__ClientId` | `client_id` aus Schritt 2 |
| `Auth__ClientSecretFile` | Datei mit dem Secret; alternativ `Auth__ClientSecret` |
| `Proxy__KnownNetworks__0`, `__1`, … | Netze der Proxys, deren Header gelten |
| `Modules__Enabled__0`, `__1`, … | nur diese Module laden; ohne Eintrag alle |

Der Container muss Authelia unter derselben öffentlichen https-Adresse erreichen wie der
Browser. Ein Name, der nur von außen auflöst, reicht nicht.

## 6. Reverse Proxy

Die Toolbox spricht im Container http auf Port 8080. Der Proxy davor macht https und muss:

- den **Host-Header unverändert** weitergeben,
- `X-Forwarded-For` und `X-Forwarded-Proto` setzen.

Für nginx:

```nginx
location / {
    proxy_pass http://toolbox:8080;   # Weg C: http://127.0.0.1:8080
    proxy_set_header Host $http_host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 8m;   # Snippets dürfen größer sein als die 1 MB, die nginx erlaubt
}
```

`Proxy__KnownNetworks` muss **jeden Schritt** abdecken, über den eine Anfrage kommt: das
Netz des Reverse Proxys **und** die [Netze von Cloudflare](https://www.cloudflare.com/ips/),
je Netz ein Eintrag in CIDR-Schreibweise.

- Fehlt das Netz des Proxys oder ist es falsch, hält die Toolbox jede Anfrage für http.
  Man erkennt es so: `/health` und Aufrufe mit Token gehen, aber `/login` antwortet mit 503
  (`redirect_uri ... does not match`), und `/docs` nennt als Server eine `http://`-Adresse.
  Außerdem gelten alle Clients als derselbe: wenige falsche Tokens sperren alle aus.
- Fehlt ein Schritt davor, etwa Cloudflare, hält die Toolbox dessen Adresse für den Absender.
  Dann teilen sich viele oder alle Nutzer ein Limit für fehlgeschlagene Token-Anmeldungen,
  und einer kann die anderen aussperren.

`ASPNETCORE_FORWARDEDHEADERS_ENABLED` **nie setzen**. Damit glaubt ASP.NET Core die Header
jedem Absender.

## 7. Benutzen

`https://toolbox.example.com/docs` öffnen, anmelden, unter `POST /api/tokens` ein Token
erzeugen. Es wird nur dieses eine Mal angezeigt.

```json
{ "name": "laptop", "modules": ["snippets"] }
```

```bash
pbpaste | curl --data-binary @- -H "Content-Type: text/plain" \
  -H "Authorization: Bearer $TBX_TOKEN" https://toolbox.example.com/api/snippets
curl -H "Authorization: Bearer $TBX_TOKEN" https://toolbox.example.com/api/snippets/latest/raw
```

## Nutzer sperren

Tokens gelten auch dann weiter, wenn der Nutzer in Authelia gesperrt ist. Deshalb zusätzlich
in der Toolbox sperren:

```bash
docker exec toolbox toolbox user list
docker exec toolbox toolbox user disable <name|id>
docker exec toolbox toolbox user enable <name|id>
```

`disable` beendet Sitzungen und Tokens sofort. Nach `enable` muss sich der Nutzer neu
anmelden und neue Tokens erzeugen.

## Sicherung

- **Datenbank von Authelia sichern.** Darin steht, unter welcher Kennung Authelia jeden
  Nutzer meldet. Geht sie verloren, vergibt Authelia neue Kennungen. Die Toolbox legt dann
  neue Nutzer an, und die sehen ihre alten Snippets nicht.
- **`/data` der Toolbox sichern.** Die Toolbox legt selbst Sicherungen der Datenbank unter
  `/data/backups` ab, aber auf derselben Platte.

## Wenn die Anmeldung nicht klappt

`/login` antwortet mit 503, die Ursache steht in `docker logs toolbox` und oft genauer im
Log von Authelia.

| Meldung | Ursache |
|---|---|
| `invalid_client` | Secret-Datei und `client_secret` in Authelia passen nicht zusammen |
| `redirect_uri ... does not match` | `redirect_uris` falsch, Host-Header geändert oder `Proxy__KnownNetworks` unvollständig |
| `Name or service not known`, Timeout | der Container erreicht Authelia nicht |
| Zertifikatsfehler | der Container vertraut dem Zertifikat nicht |

## Wenn schon der Start oder der Proxy nicht klappt

| Meldung | Ursache |
|---|---|
| `network ... declared as external, but could not be found` | Netzname in `compose.yml` falsch oder Netz noch nicht angelegt |
| Container startet immer wieder neu, Log: `ist kein Netz in CIDR-Schreibweise` | `Proxy__KnownNetworks__0` ist kein Subnetz, etwa ein stehen gelassener Platzhalter |
| nginx: `host not found in upstream "toolbox"` | Proxy und Toolbox hängen nicht im selben Netz, oder die Toolbox läuft nicht |
