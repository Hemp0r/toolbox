# Toolbox mit Authelia betreiben

Geprüft mit Authelia 4.39.28.

Noch kein Authelia und kein Reverse Proxy vorhanden? Dann das [Startpaket](startpaket.md) nehmen.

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

Den Inhalt von `private.pem` in die Konfiguration übernehmen und die beiden Dateien danach
löschen: `rm -f private.pem public.pem`.

Danach Authelia neu starten. Den zweiten Faktor (TOTP) richtet jeder Nutzer im
Authelia-Portal ein. Bei der Anmeldung fragt Authelia, ob die Toolbox zugreifen darf.

## 3. Ordner auf Unraid vorbereiten

Der Datenordner muss auf einer **lokalen Platte** liegen, nicht auf einer Netzwerkfreigabe,
sonst kann die SQLite-Datenbank beschädigt werden. Am besten direkt auf dem Cache-Pool. Er darf auch nicht mit `noexec`
eingebunden sein, denn darin liegen die Programme der Module.

```bash
mkdir -p /mnt/cache/appdata/toolbox/data
# Secret aus Schritt 1 ablegen: Befehl ausführen, Secret einfügen, Enter. So landet es
# nicht in der Shell-Historie.
read -rs SECRET && printf '%s' "$SECRET" > /mnt/cache/appdata/toolbox/client_secret; unset SECRET
chown -R 99:100 /mnt/cache/appdata/toolbox
chmod 700 /mnt/cache/appdata/toolbox/data
chmod 400 /mnt/cache/appdata/toolbox/client_secret
```

`99:100` ist `nobody:users`, dazu gehört `user: "99:100"` in der Compose-Datei. Ohne diese
Zeile läuft der Container als Benutzer 1654, dann muss der Ordner 1654 gehören.

Passen die Rechte nicht, bricht der Start ab und das Log nennt Pfad und Benutzer-ID.

In `/data` liegen Datenbank, Sicherungen und die Schlüssel der Sitzungs-Cookies, alles
unverschlüsselt. `chmod 700` hält andere Benutzer und Container mit anderer Benutzer-ID davon
fern. Den Ordner auch nicht über eine Netzwerkfreigabe anbieten.

## 4. Netz für den Reverse Proxy

Die Toolbox braucht ein **selbst angelegtes** Docker-Netz. Welcher Weg dorthin passt, hängt
davon ab, in welchem Netz der Proxy heute ist. Zuerst nachsehen, das ändert nichts:

```bash
docker inspect <proxy-container> --format '{{range $name, $net := .NetworkSettings.Networks}}{{println $name}}{{end}}' \
  | xargs -n1 docker network inspect --format '{{.Name}} {{.Driver}}'
```

Dann **genau einen** Weg gehen, den der ersten passenden Tabellenzeile:

| Ausgabe, von oben nach unten prüfen | Weg |
|---|---|
| irgendeine Zeile endet auf `macvlan` oder `ipvlan` (auf Unraid etwa `br0`) | D: eigene LAN-Adresse |
| `host host`, oder der Proxy ist kein Container | C: Netz des Servers |
| ein Name außer `bridge`, dahinter `bridge` | A: eigenes Netz |
| nur `bridge bridge` | B: Standardnetz |

**A: eigenes Netz.** Nichts anlegen und am Proxy nichts ändern. Der Name aus der Ausgabe ist
`<docker-netz-des-proxys>` in `compose.example.yml`.

**B: Standardnetz `bridge`.** Dort findet der Proxy die Toolbox nicht unter ihrem Namen.
`<docker-netz-des-proxys>` in `compose.example.yml` ist hier `proxynet`.

```bash
docker network create proxynet
docker network connect proxynet <proxy-container>
```

Das startet den Proxy nicht neu, geht aber verloren, wenn er neu erstellt wird, etwa bei
einem Update. Die Toolbox antwortet dann mit 502, teils erst nach 30 Sekunden, die anderen
Seiten laufen weiter, und im nginx-Log steht `toolbox could not be resolved`. Dann den
`connect`-Befehl erneut ausführen.

**Achtung:** Die nächste Änderung erstellt den Proxy neu, alle Seiten dahinter sind solange
weg. Dauerhaft ist, `proxynet` in den Einstellungen des Containers als sein Netz zu wählen
(in Unraid vermutlich „Network Type“ in der Vorlage).

**C: Netz `host` oder kein Container.** Nur das Netz anlegen, **nichts** daran anhängen:

```bash
docker network create proxynet
```

`<docker-netz-des-proxys>` in `compose.example.yml` ist hier `proxynet`. In `compose.yml` die
Zeile `ports:` und die mit `8080` darunter einkommentieren. Der Proxy leitet an `http://127.0.0.1:8080` weiter.
Die Toolbox sieht ihn unter der Gateway-Adresse von `proxynet`, nicht unter `127.0.0.1`; die
liegt im Subnetz unten.

**D: eigene LAN-Adresse.** Das Netz des Proxys **nicht wechseln**, sonst verliert er seine
Adresse und alle Seiten dahinter fallen aus. `proxynet` kommt zusätzlich dazu und ist
`<docker-netz-des-proxys>` in `compose.example.yml`. Zuerst die Standardroute des Proxys
merken, das ist die Zeile mit dem Ziel `00000000`:

```bash
docker exec <proxy-container> cat /proc/net/route | awk '$2=="00000000"'
```

Kommt keine Zeile, ist **nichts geprüft**: dann nicht weitermachen. Sonst anhängen und
denselben Befehl wiederholen:

```bash
docker network create proxynet
docker network connect proxynet <proxy-container>
docker exec <proxy-container> cat /proc/net/route | awk '$2=="00000000"'
```

Die Zeile muss gleich geblieben sein. Sonst geht der Verkehr des Proxys jetzt über das
falsche Netz. Dann sofort die Docker-Version ansehen:

```bash
docker version --format '{{.Server.Version}}'
```

Ab Version 28 abhängen und mit Vorrang für das LAN neu anhängen, danach die Route erneut
prüfen:

```bash
docker network disconnect proxynet <proxy-container>
docker network connect --gw-priority=-1 proxynet <proxy-container>
```

Bei einer älteren Version nur den `disconnect` ausführen, das stellt die alte Route wieder
her. Weg D geht dann erst nach einem Docker-Update.

Wird der Proxy neu erstellt, etwa bei einem Update, ist `proxynet` weg: Die Toolbox antwortet
mit 502, die anderen Seiten laufen weiter, und im nginx-Log steht
`toolbox could not be resolved`. Dann erneut anhängen und die Route wie oben prüfen. War
`--gw-priority=-1` nötig, gehört es auch jetzt dazu:

```bash
docker network connect --gw-priority=-1 proxynet <proxy-container>   # sonst ohne --gw-priority
```

**Für alle Wege:** Das Subnetz des Netzes auslesen, bei A mit dessen Namen statt `proxynet`.
Jede ausgegebene Zeile ist ein Eintrag für `Proxy__KnownNetworks`:

```bash
docker network inspect proxynet --format '{{range .IPAM.Config}}{{println .Subnet}}{{end}}'
```

**Achtung:** Beim Ändern der Docker-Einstellungen von Unraid werden alle Container
angehalten. Damit selbst angelegte Netze einen Neustart überstehen, muss dort vermutlich
unter Settings > Docker „Preserve user defined networks“ eingeschaltet sein.

## 5. Container starten

`compose.example.yml` nach `compose.yml` kopieren, alle `<...>` ersetzen und starten:

```bash
docker compose up -d
```

Das Image baut GitHub und legt es unter `ghcr.io/hemp0r/toolbox` ab, für `linux/amd64`:

| Tag | Inhalt |
|---|---|
| `latest` | aktueller Stand von `main`, jede Woche neu gebaut |
| `1.2.3`, `1.2` | Version aus dem Git-Tag `v1.2.3` |
| `sha-<commit>` | genau dieser Commit |

Antwortet ghcr.io mit `denied` oder `unauthorized`, ist das Paket noch privat. Entweder auf GitHub in den
Einstellungen des Pakets auf „Public“ stellen oder auf dem Server einmal `docker login ghcr.io`
ausführen, mit einem klassischen Token, das nur `read:packages` darf.

Wer das Image selbst baut, ändert die Zeilen in `compose.yml` wie dort beschrieben und startet mit
`docker compose up -d --build`. Auf einem anderen Rechner gehört für Unraid die Plattform dazu:
`docker build --platform linux/amd64 -t toolbox .`

| Einstellung | Bedeutung |
|---|---|
| `Auth__Authority` | Adresse von Authelia, mit https |
| `Auth__ClientId` | `client_id` aus Schritt 2 |
| `Auth__ClientSecretFile` | Datei mit dem Secret; alternativ `Auth__ClientSecret` |
| `Auth__Groups` | `true` liest die Gruppen der Nutzer aus Authelia, siehe [Admins und Gruppen](#admins-und-gruppen); Vorgabe `false` |
| `Auth__AdminGroup` | wer in dieser Gruppe ist, ist Admin; nur zusammen mit `Auth__Groups` |
| `Proxy__KnownNetworks__0`, `__1`, … | Netze der Proxys, deren Header gelten |
| `Modules__Enabled__0`, `__1`, … | nur diese der Module laden, die unter `/modules` eingebunden sind und [im Kern](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md#module-im-kern) laufen; ohne Eintrag alle. Die mitgelieferten schaltet ein Admin auf der Seite „Module“ ab |
| `Modules__Directory` | Ordner für Module im eigenen Prozess, Vorgabe `/data/modules`. Er muss auf einer lokalen Platte liegen, und Programme darin müssen starten dürfen (kein `noexec`) |
| `Modules__Catalog` | `false` schaltet den [Katalog](#der-katalog) ab, eine `https`-Adresse nimmt einen anderen; Vorgabe ist der Katalog der Toolbox |
| `Modules__AllowCommunity` | `true` lässt Admins [fremde Repositories](#module-aus-fremden-repositories) eintragen; Vorgabe `false` |
| `Modules__AllowUpload` | `true` lässt Admins eigene [Module hochladen](#module-installieren); Vorgabe `false` |
| `Modules__AllowUnprotected` | `true` lässt hochgeladene Module und solche aus fremden Repositories auch laufen, wenn der Server sie nicht [abschotten](modul-vertrag.md#schutz) kann. Sie können dann alles lesen und ändern, was die Toolbox kann; Vorgabe `false` |
| `Mcp__AllowedNetworks__0`, `__1`, … | Rechner, von denen KI-Agenten zugreifen dürfen; ohne Eintrag aus, siehe [mcp.md](mcp.md) |
| `Modules__Settings__<id>__<einstellung>` | Einstellung eines Moduls, siehe [Einstellungen der Module](#einstellungen-der-module) |
| `Mcp__Port` | Port für KI-Agenten, Vorgabe 8081; **nie** in den Reverse Proxy eintragen |
| `Share__Url` | eigene Adresse für [öffentliche Links](#öffentliche-links), mit https und ohne Pfad; ohne Eintrag ist nichts öffentlich |
| `Share__Port` | Port für öffentliche Links, Vorgabe 8082 |

### Einstellungen der Module

Manche Module haben Zahlen, die du ändern kannst. Welche es sind, steht unter `settings` in ihrer `module.json`. Bei „Dateien“:

| Einstellung | Bedeutung | Erlaubt | Vorgabe |
|---|---|---|---|
| `Modules__Settings__dateien__maxFileMegabytes` | größte Datei | 1 bis 1048576 | 1024 |
| `Modules__Settings__dateien__maxUserMegabytes` | alle Dateien eines Nutzers zusammen | 1 bis 1073741824 | 10240 |
| `Modules__Settings__dateien__days` | so viele Tage bleibt eine Datei liegen | 1 bis 3650 | 7 |

In `compose.yml`:

```yaml
    environment:
      Modules__Settings__dateien__maxFileMegabytes: "2048"
      Modules__Settings__dateien__days: "14"
```

Danach `docker compose up -d`. Es zählen nur Ziffern, also `2048` und nicht `2.048` oder `2 GB`. Passt ein Wert nicht, läuft nur dieses
Modul nicht, und der Grund steht auf der Seite „Module“ und im Log. Installiert bleibt es: Wert berichtigen, neu starten, fertig. Einen
falsch geschriebenen Namen nennt das Log beim Start als Warnung, dann gilt die Vorgabe.

Die früheren Namen `Dateien__MaxFileMegabytes`, `Dateien__MaxUserMegabytes` und `Dateien__Days` wirken nicht mehr, `Dateien__Directory`
entfällt ganz. Sind sie noch gesetzt, nennt das Log den neuen Namen.

**Platz für Dateien:** Abgelegte Dateien liegen in `/data/modules/dateien/data/dateien`, je Nutzer bis zu 10 GB. Einen eigenen Ort dafür
gibt es nicht. Reicht die Platte nicht, bekommt ganz `/data` eine größere, lokale. Blieben weniger als 1 GB frei, lehnt die Toolbox neue
Dateien ab.

**Dateien von früher:** Bis zu diesem Update lagen sie in `/data/dateien`. Das neue Modul fängt leer an und übernimmt sie nicht. Lade
vorher herunter, was du noch brauchst. Danach fasst die Toolbox den Ordner nicht mehr an. Ist alles da, kannst du ihn löschen.

Der Container muss Authelia unter derselben öffentlichen https-Adresse erreichen wie der
Browser. Ein Name, der nur von außen auflöst, reicht nicht.

## 6. Reverse Proxy

Die Toolbox spricht im Container http auf Port 8080. Der Proxy davor macht https und muss:

- den **Host-Header unverändert** weitergeben,
- `X-Forwarded-For` auf die Adresse des Absenders und `X-Forwarded-Proto` auf das Schema setzen.

Für nginx, im `server`-Block der Toolbox:

```nginx
# Nur hinter Cloudflare: je Netz von https://www.cloudflare.com/ips/ eine Zeile.
# Bei einem Cloudflare-Tunnel stattdessen die Adresse, unter der nginx cloudflared sieht.
set_real_ip_from <cloudflare-netz>;
real_ip_header CF-Connecting-IP;

location / {
    resolver 127.0.0.11 valid=30s;      # DNS von Docker
    set $toolbox http://toolbox:8080;
    proxy_pass $toolbox;                # Weg C: diese drei Zeilen ersetzen durch
                                        # proxy_pass http://127.0.0.1:8080;
    proxy_set_header Host $http_host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 32m;  # für Bilder bis 30 MB und Dateien in Teilen zu 20 MB, sonst nur 1 MB
    proxy_read_timeout 100s;   # die Toolbox rechnet an einem Bild bis zu 90 Sekunden, nginx wartet sonst nur 60
    proxy_buffer_size 16k;     # sonst kann /login nach mehreren Abbrüchen mit 502 antworten
    proxy_buffers 8 16k;
}
```

Durch die Variable sucht nginx den Namen `toolbox` erst bei der Anfrage. Fehlt er, antwortet
nur die Toolbox mit 502, und nginx startet trotzdem mit allen anderen Seiten. Ein festes
`proxy_pass http://toolbox:8080;` würde in diesem Fall den ganzen Proxy am Start hindern.

In `Proxy__KnownNetworks` gehört **nur das Netz des Reverse Proxys** aus Schritt 4, in
CIDR-Schreibweise. Die Netze von Cloudflare gehören in nginx, nicht hierher: Sonst könnten
andere Cloudflare-Kunden der Toolbox einen falschen Absender vortäuschen und so die Limits
umgehen.

- Fehlt das Netz des Proxys oder ist es falsch, hält die Toolbox jede Anfrage für http.
  Man erkennt es so: `/health` und Aufrufe mit Token gehen, aber `/login` antwortet mit 503
  (`redirect_uri ... does not match`), und `/docs` nennt als Server eine `http://`-Adresse.
  Außerdem gelten alle Clients als derselbe: wenige falsche Tokens oder Anmeldeversuche
  sperren alle aus.
- Die Seiten installierter Module kommen von derselben Adresse, unter `/m-files/`. Der Proxy darf diesen Pfad nicht anders
  behandeln und keine eigene `Content-Security-Policy` und kein `X-Frame-Options` setzen, sonst bleiben sie leer.
- Seiten unter einer anderen Domain können die Toolbox nicht einbetten, auch kein Dashboard in einem iframe.
- Fehlt in nginx ein Netz von Cloudflare, hält die Toolbox dessen Adresse für den Absender.
  Dann teilen sich viele oder alle Nutzer die Limits für fehlgeschlagene Token-Anmeldungen
  und für Anfragen an die Anmeldung, und einer kann die anderen aussperren.

`ASPNETCORE_FORWARDEDHEADERS_ENABLED` **nie setzen**. Damit glaubt ASP.NET Core die Header
jedem Absender.

## 7. Benutzen

`https://toolbox.example.com` öffnen und **gleich selbst** anmelden: Bis die Einrichtung abgeschlossen ist, wird Admin,
wem das älteste Konto gehört, bei einer neuen Toolbox also, wer sich zuerst anmeldet. Die Einrichtung öffnet sich von
selbst und fragt, wer welche Module benutzen darf. Bis dahin darf jeder alles benutzen. Wer sich darauf nicht verlassen
will, setzt vor dem ersten Start `Auth__AdminGroup`, siehe [Admins und Gruppen](#admins-und-gruppen).

Webseite und Desktop-App beschreibt
[oberflaeche.md](oberflaeche.md). Der Rest dieses Abschnitts ist für Aufrufe mit `curl`.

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

Je Nutzer sind höchstens 1.000 Snippets und zusammen 100 MiB möglich. Danach antwortet die
Toolbox mit 409, bis alte Snippets gelöscht oder abgelaufen sind.

## Öffentliche Links

Nur nötig, wenn ein Modul Einträge auch ohne Anmeldung erreichbar machen soll. Dafür bekommt die Toolbox eine zweite,
eigene Adresse, im Folgenden `link.example.com`, und einen eigenen Port: An 8082 gibt es nur, was eigens als öffentlich
angemeldet ist, alles andere antwortet mit 404. Webseite, API und Anmeldung bleiben an 8080.

1. **DNS und Zertifikat:** `link.example.com` zeigt auf denselben Reverse Proxy wie `toolbox.example.com`, und das
   Zertifikat gilt auch für diesen Namen.
2. **nginx:** einen zweiten `server`-Block anlegen. Er leitet an **8082** weiter, sonst gleicht er dem ersten. Hinter
   Cloudflare braucht auch er dessen Zeilen, sonst teilen sich alle Besucher das Limit von 60 Anfragen je Minute.
   Eine vorgeschaltete Anmeldung wie `auth_request` gehört hier nicht hinein.

   ```nginx
   server {
       listen 443 ssl;
       server_name link.example.com;
       ssl_certificate     <zertifikat>;
       ssl_certificate_key <schlüssel-des-zertifikats>;

       # Nur hinter Cloudflare: dieselben Zeilen wie im Block der Toolbox (Schritt 6).
       set_real_ip_from <cloudflare-netz>;
       real_ip_header CF-Connecting-IP;

       location / {
           resolver 127.0.0.11 valid=30s;      # DNS von Docker
           set $toolbox http://toolbox:8082;
           proxy_pass $toolbox;                # Weg C: diese drei Zeilen ersetzen durch
                                               # proxy_pass http://127.0.0.1:8082;
           proxy_set_header Host $http_host;
           proxy_set_header X-Forwarded-For $remote_addr;
           proxy_set_header X-Forwarded-Proto $scheme;
       }
   }
   ```

3. **Toolbox:** in `compose.yml` die Zeile `Share__Url` einkommentieren und `https://link.example.com` eintragen, bei
   Weg C auch die `ports`-Zeile mit `8082`. Danach `docker compose up -d`.
4. **Prüfen:**

   ```bash
   curl -i https://link.example.com/login
   ```

   Richtig ist **404** mit „Diesen Link gibt es nicht oder nicht mehr.“ Kommt eine Weiterleitung zur Anmeldung, zeigt
   der neue Block auf 8080 statt 8082: sofort ändern, sonst steht die ganze Toolbox auch unter dieser Adresse. Bei 502
   ist Port 8082 zu, weil `Share__Url` fehlt, oder nginx erreicht die Toolbox nicht (Schritt 4).

Port 8082 nie direkt ins Internet stellen, denn die Toolbox spricht dort nur http.

## Abmelden

`POST /logout` beendet **alle** Sitzungen des Nutzers, auch die auf anderen Geräten. Tokens
gelten weiter; sie einzeln mit `DELETE /api/tokens/{id}` widerrufen.

Das geht nur aus einer gültigen Sitzung. Ist die eigene schon abgelaufen, zum Beispiel wenn ein
Cookie gestohlen wurde, zuerst neu anmelden und dann abmelden.

Ohne Abmelden endet eine Sitzung nach 8 Stunden ohne Nutzung, spätestens 7 Tage nach dem Login.

## Admins und Gruppen

Admins schalten auf der Webseite unter „Module“ Module ab und legen fest, wer sie benutzen darf. Zugriff auf ein Modul
gibt das nicht von selbst. Verwalten geht nur im Browser, nie mit einem Token.

Admin wird man auf drei Wegen:

- **Einrichtung:** einmalig, siehe [Schritt 7](#7-benutzen). Danach ist sie für immer weg.
- **Befehl:** geht jederzeit, auch wenn es keinen Admin mehr gibt. Wer vor der Einrichtung so ernannt wird, sieht sie
  anstelle des ältesten Kontos.

  ```bash
  docker exec toolbox toolbox user admin <name|id>
  docker exec toolbox toolbox user unadmin <name|id>
  ```

- **Gruppe:** `Auth__AdminGroup` nennt eine Gruppe aus Authelia. Dann sehen auch die Einrichtung nur ihre Mitglieder.

Für Gruppen `Auth__Groups: "true"` setzen. Nennt der Client in Authelia eigene `scopes`, gehört `groups` dazu, sonst
scheitert die Anmeldung; ohne die Angabe erlaubt Authelia sie von sich aus:

```yaml
        scopes: ['openid', 'profile', 'groups']
```

Bei der nächsten Anmeldung fragt Authelia einmal neu, ob die Toolbox zugreifen darf.

**Achtung:** Gruppen erfährt die Toolbox nur bei der Anmeldung. Wer in Authelia eine Gruppe verliert, behält ihre Rechte
in einer offenen Sitzung noch bis zu 7 Tage und mit einem Token, bis er sich wieder anmeldet. Sofort wirken Änderungen auf
der Seite „Module“ und `user disable`.

## Module installieren

Snippets und Module, die nicht fest zur Toolbox gehören, laufen im [eigenen Prozess](modul-vertrag.md). Was mit dem Image
kommt, installiert die Toolbox beim ersten Start selbst und gibt es für alle frei, außer es will Verbindungen nach außen oder
Downloads. Admins verwalten sie auf der Seite
„Module“, siehe [oberflaeche.md](oberflaeche.md#module-verwalten). Bringt ein neues Image eine neuere Version eines
installierten Moduls mit, spielt die Toolbox sie nach dem Start selbst ein, außer sie will mehr Rechte oder Downloads: Dann
wartet sie auf einen Admin.

Eigene Pakete hochladen geht erst mit `Modules__AllowUpload: "true"`. **Damit führt der Server Programme aus, die ein Admin
hochlädt.** Wer eine Admin-Sitzung stiehlt, kann es dann auch. Deshalb am besten nur zum Installieren einschalten und danach
wieder aus; installierte Module laufen weiter. Installiere nur, wem du vertraust.

- **Schutz:** Was der Server absperren kann, steht unten auf der Seite „Module“. Ohne Schutz der Dateien startet ein
  hochgeladenes Modul nur mit `Modules__AllowUnprotected: "true"`, und dann kann es alles lesen und ändern, was die Toolbox
  kann.
- **Platz:** Pakete und Daten liegen in `/data/modules`, je Modul die laufende und die vorige Version. Beim Installieren braucht
  es kurz mehr, bei großen Paketen gut 1 GB.
- **Reverse Proxy:** Er muss wie in [Schritt 6](#6-reverse-proxy) 32 MB durchlassen, Pakete kommen in Teilen von 20 MB an.
- **Downloads:** Manche Pakete laden beim Installieren Programme nach, etwa von GitHub. Dafür braucht der Container
  Verbindung nach außen.

### Der Katalog

Auf der Seite „Module“ stehen auch Module und neuere Versionen aus dem Katalog der Toolbox. **Von selbst installiert sich
daraus nichts**, das macht immer ein Admin. So kommt ein Update für Snippets auch ohne neues Image an.

- **Verbindungen:** Einmal am Tag fragt der Server nach der Liste, Pakete lädt er erst auf „Ansehen“. Er muss dafür
  `github.com`, `raw.githubusercontent.com` und `release-assets.githubusercontent.com` über https erreichen (Stand Dezember
  2026). Ohne Internet läuft alles weiter, nur neue Angebote fehlen.
- **Was GitHub erfährt:** die Adresse deines Servers und dass dort eine Toolbox läuft. Welche Module und Nutzer es gibt, steht in
  keiner Anfrage. Wer ein Paket ansieht, lädt es dort herunter.
- **Prüfung:** Ein Paket muss genau die Prüfsumme haben, die in der Liste steht.
- **Abschalten:** `Modules__Catalog: "false"`. Installierte Module laufen weiter.
- **Eigener Katalog:** `Modules__Catalog: "https://example.com/toolbox.json"`. Er ersetzt den der Toolbox. Trage nur eine Adresse ein,
  der du vertraust: Ihre Module laufen auf deinem Server.
- **Zurück zu einem älteren Image:** Images von vor dem Katalog starten Module nicht, die von dort kamen. Die Daten bleiben
  liegen, und mit dem neueren Image laufen sie wieder.

### Module aus fremden Repositories

Mit `Modules__AllowCommunity: "true"` dürfen Admins auf der Seite „Module“ unter „Quellen“ die Adresse eines Git-Repositorys
eintragen, höchstens 20. Dessen Module und Updates stehen dann neben denen der Toolbox. Auch hier installiert sich nichts von selbst.

**Das ist fremder Code, den niemand von der Toolbox geprüft hat.** Deshalb ist es ausgeschaltet: Wer eine Admin-Sitzung stiehlt,
könnte sonst mit einer eigenen Adresse eigene Programme auf deinen Server bringen.

- **Schutz:** wie bei hochgeladenen Modulen. Ohne Schutz der Dateien starten sie nur mit `Modules__AllowUnprotected: "true"`.
- **Was eine Quelle erfährt:** die Adresse deines Servers, dass dort eine Toolbox läuft, und wann. Der Server fragt sie einmal am Tag
  und lädt ein Paket erst auf „Ansehen“. Module und Nutzer stehen in keiner Anfrage. Die Seite im Browser fragt dort nie selbst.
- **Der Besitzer kann wechseln:** Du vertraust der Adresse, nicht der Person. Gehört ein Repository plötzlich jemand anderem, kommen
  seine Updates von dort. Sie warten auf deine Zustimmung, mehr Rechte und Downloads stehen vorher da.
- **IDs der Toolbox:** Ein fremdes Repository kann kein Modul der Toolbox ersetzen, auch nicht mit einer höheren Version. Mit
  `Modules__Catalog: "false"` gilt das nur für die Module im Image, denn die Liste des Katalogs hat der Server dann nicht.
- **Zwei Quellen, dieselbe ID:** Updates kommen nur von der Adresse, aus der das Modul stammt.
- **Heimnetz:** Liegt der eingetragene Server beim Eintragen in deinem Netz, etwa ein eigenes Gitea, darf der Server genau ihn auf
  genau diesem Port erreichen. Die Seite zeigt dann „im Heimnetz“. Jede andere Quelle, auch über eine Weiterleitung oder einen
  Namen, der später woanders hinzeigt, führt nicht in dein Netz. Zieht ein Server vom Internet ins Heimnetz um, entferne die Adresse und trage sie
  neu ein. Weltweit gültige IPv6-Adressen von Geräten zu Hause erkennt die Toolbox nur, wenn ihr Container selbst eine im selben
  Netz hat.
- **Zertifikat:** Auch im Heimnetz geht nur https mit einem Zertifikat, dem der Container vertraut.
- **Abschalten:** Ohne den Schalter fragt der Server keine Adresse mehr. Installierte Module laufen weiter, ohne Updates.
- **Zurück zu einem älteren Image:** Es zeigt diese Module als gestört. Ihre Daten bleiben liegen, und mit dem neueren Image laufen
  sie wieder.

Die Adressen stehen in `/data/modules/.katalog/quellen.json`. Ist die Datei beschädigt, sagt es die Seite, und der Katalog
der Toolbox geht weiter.

## Nutzer sperren

Eine Sperre **nur in Authelia** reicht nicht: Sie verhindert neue Anmeldungen, aber Tokens
gelten bis zu ihrem Ablauf weiter und eine laufende Sitzung noch bis zu 7 Tage. Deshalb
zusätzlich in der Toolbox sperren:

```bash
docker exec toolbox toolbox user list
docker exec toolbox toolbox user disable <name|id>
docker exec toolbox toolbox user enable <name|id>
```

`disable` beendet Sitzungen und Tokens sofort. Nach `enable` muss sich der Nutzer neu
anmelden und neue Tokens erzeugen.

## Updates

Regelmäßig, zum Beispiel monatlich, das neue Image holen. Nur so kommen Sicherheitsupdates von
.NET und Ubuntu an; ein Neustart allein reicht nicht. Im Ordner mit der `compose.yml`:

```bash
docker compose pull
docker compose up -d
```

Wer selbst baut, nimmt `docker compose build --pull` statt `docker compose pull`; das holt die aktuellen
Basis-Images. Vor Datenbankänderungen sichert die Toolbox selbst.

Gibt es noch keinen Admin, sieht nach dem Update das älteste Konto die [Einrichtung](#7-benutzen), bis sie abgeschlossen
ist. Mit `Auth__AdminGroup` sehen sie stattdessen die Mitglieder der Gruppe.

## Sicherung

- **Datenbank von Authelia sichern.** Darin steht, unter welcher Kennung Authelia jeden
  Nutzer meldet. Geht sie verloren, vergibt Authelia neue Kennungen. Die Toolbox legt dann
  neue Nutzer an, und die sehen ihre alten Snippets nicht.
- **Sicherungen der Toolbox woandershin kopieren.** Sie legt sie selbst unter `/data/backups`
  ab, täglich und vor Datenbankänderungen, aber auf derselben Platte. Diese Dateien kann man
  jederzeit kopieren, auch die Unterordner: Darin liegen die der Module mit eigenen Daten, etwa `snippets`.
  `/data` als Ganzes nur bei gestopptem Container, sonst sind die Datenbanken in der Kopie womöglich unbrauchbar.

## Wiederherstellen

**Achtung:** Eine alte Sicherung bringt widerrufene Tokens zurück und entsperrt Nutzer, die
erst danach gesperrt wurden. Auch Admins und Zugriffe auf Module sind danach auf dem alten Stand.

Zuerst die passende Sicherung heraussuchen:

```bash
ls -l /mnt/cache/appdata/toolbox/data/backups
```

Sie enthält alles außer den Daten der Module im eigenen Prozess, also auch keine Snippets. Die holt der
[Abschnitt danach](#ein-modul-im-eigenen-prozess) zurück.

Dann ihren Namen in der ersten Zeile eintragen und den Block ausführen. Er hebt den bisherigen
Stand in einem eigenen Ordner auf und hält beim ersten Fehler an:

```bash
SICHERUNG=daily-JJJJMMTT-HHMMSS.db
cd /mnt/cache/appdata/toolbox/data &&
test -f "backups/$SICHERUNG" &&
docker stop toolbox &&
cp -a . "../data-vorher-$(date +%Y%m%d-%H%M%S)" &&
rm -f toolbox.db-wal toolbox.db-shm &&   # sonst mischt SQLite den alten Stand hinein
cp "backups/$SICHERUNG" toolbox.db &&
chown 99:100 toolbox.db &&
docker start toolbox
```

Erscheint am Ende nicht `toolbox`, ist ein Schritt fehlgeschlagen: Ursache beheben und den
Block wiederholen. Danach mit `docker exec toolbox toolbox user list` prüfen, wer wieder
gesperrt werden muss und wer Admin ist. Die Ordner `data-vorher-…` löschen, wenn alles läuft.

### Ein Modul im eigenen Prozess

Seine Daten sind eine eigene Datenbank, `modules/<id>/data/module.db`, bei Snippets also `modules/snippets/data/module.db`.
Gesichert wird sie täglich und vor Updates, die sie ändern, unter `backups/<id>`. Sicherungen von vor einem Update passen auch zur neuen Version: Sie bringt sie beim
nächsten Start auf den neuen Stand. Umgekehrt geht es nicht.

```bash
ls -l /mnt/cache/appdata/toolbox/data/backups/<id>
```

ID und Sicherung eintragen und den Block ausführen. Er hebt die bisherigen Daten des Moduls auf und hält beim ersten Fehler an:

```bash
MODUL=<id>
SICHERUNG=daily-JJJJMMTT-HHMMSS.db
cd /mnt/cache/appdata/toolbox/data &&
test -f "backups/$MODUL/$SICHERUNG" &&
docker stop toolbox &&
cp -a "modules/$MODUL/data" "../$MODUL-vorher-$(date +%Y%m%d-%H%M%S)" &&
rm -f "modules/$MODUL/data/module.db-wal" "modules/$MODUL/data/module.db-shm" "modules/$MODUL/data/module.db-journal" &&
( for E in "" -wal -journal; do   # zu mancher Sicherung gehört eine zweite Datei
    test ! -f "backups/$MODUL/$SICHERUNG$E" ||
      cp "backups/$MODUL/$SICHERUNG$E" "modules/$MODUL/data/module.db$E" || exit 1
  done ) &&
chown 99:100 "modules/$MODUL/data/module.db"* &&
docker start toolbox
```

Andere Dateien neben `module.db` sichert die Toolbox nicht.

## Wenn die Anmeldung nicht klappt

`/login` antwortet mit 503, die Ursache steht in `docker logs toolbox` und oft genauer im
Log von Authelia.

| Meldung | Ursache |
|---|---|
| `invalid_client` | Secret-Datei und `client_secret` in Authelia passen nicht zusammen |
| `redirect_uri ... does not match` | `redirect_uris` falsch, Host-Header geändert oder `Proxy__KnownNetworks` unvollständig |
| `Name or service not known`, Timeout | der Container erreicht Authelia nicht |
| Zertifikatsfehler | der Container vertraut dem Zertifikat nicht |

Antwortet `/login` mit 429, kamen von dieser Adresse mehr als 20 Anfragen an die Anmeldung in
einer Minute: kurz warten. Trifft es mehrere Nutzer zugleich, `Proxy__KnownNetworks` prüfen
(Schritt 6).

## Wenn schon der Start oder der Proxy nicht klappt

| Meldung | Ursache |
|---|---|
| `network ... declared as external, but could not be found` | Netzname in `compose.yml` falsch oder Netz noch nicht angelegt |
| Container startet immer wieder neu, Log: `is not a network in CIDR notation` | `Proxy__KnownNetworks__0` ist kein Subnetz, etwa ein stehen gelassener Platzhalter |
| Container startet immer wieder neu, Log: `"Share:Url" must be an https address without a path` | `Share__Url` ist etwa `http://…`, hat einen Pfad oder ist ein stehen gelassener Platzhalter |
| `/health` meldet `Degraded`, ein Modul „läuft nicht“ | Der Grund steht auf der Seite „Module“ und in `docker logs toolbox`; die übrigen Module laufen weiter |
| Toolbox antwortet mit 502, nginx-Log: `toolbox could not be resolved` | Proxy und Toolbox nicht im selben Netz, etwa nach dem Neuerstellen des Proxys (Schritt 4), oder die Toolbox läuft nicht |
