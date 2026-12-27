#!/usr/bin/env bash
# Startet ein Image so abgesichert wie in compose.example.yml und wartet, bis Kern und Module laufen.
# Aufruf: bash .github/image-testen.sh <image>
set -euo pipefail

name="toolbox-test-$$"
trap 'docker rm -f "$name" "$name-offen" >/dev/null 2>&1 || true' EXIT

# Authelia muss dafür nicht erreichbar sein, erst eine Anmeldung fragt dort nach.
# "exec", weil Module mit eigenen Bibliotheken in C aus /data laufen. Ein tmpfs verbietet das sonst, ein Ordner nicht.
# Aufruf: starten <name> <image> [weitere Angaben für docker run]
starten() {
  docker run -d --name "$1" \
    --user 99:100 --cap-drop ALL --security-opt no-new-privileges:true --read-only \
    --tmpfs /tmp:size=64m --tmpfs /data:uid=99,gid=100,exec --memory 768m --pids-limit 256 \
    -p 127.0.0.1::8080 -p 127.0.0.1::8081 -p 127.0.0.1::8082 \
    -e Auth__Authority=https://auth.example.com -e Auth__ClientId=toolbox -e Auth__ClientSecret=test -e Modules__Catalog=false \
    "${@:3}" "$2" >/dev/null
}
starten "$name" "$1"
starten "$name-offen" "$1" -e Share__Url=https://link.example.com
url="http://$(docker port "$name" 8080/tcp | head -n 1)"

health=""
for _ in $(seq 30); do
  health=$(curl -fsS --max-time 2 "$url/health" 2>/dev/null || true)
  [ -n "$health" ] && break
  sleep 1
done

# "Degraded" heißt: ein Modul im Image lädt nicht.
if [ "$health" != "Healthy" ]; then
  echo "Zustand: ${health:-keine Antwort}" >&2
  docker logs "$name" >&2
  exit 1
fi
# Ein Modul, das im Image fehlt, fiele sonst nicht auf.
expected=$(for project in "$(dirname "$0")"/../src/Modules/*/*.csproj; do
  [ -e "$project" ] || continue
  basename "$project" .csproj | sed 's/^Toolbox\.//' | tr '[:upper:]' '[:lower:]'
done | LC_ALL=C sort | xargs)
found=$(docker exec "$name" ls /app/modules | LC_ALL=C sort | xargs)
if [ "$expected" != "$found" ]; then
  echo "Module unter src/Modules: $expected" >&2
  echo "Module im Image:          $found" >&2
  exit 1
fi
# Dasselbe für die Pakete. Ob sie sich installieren und laufen, prüft module-testen.py.
packages=$(for project in "$(dirname "$0")"/../src/Packages/*/*.csproj; do
  basename "$project" .csproj | sed 's/^Toolbox\.//' | tr '[:upper:]' '[:lower:]'
done | LC_ALL=C sort | xargs)
packed=$(docker exec "$name" ls /app/packages | sed 's/-[0-9.]*\.zip$//' | LC_ALL=C sort | xargs)
installed=$(docker exec "$name" ls /data/modules | LC_ALL=C sort | xargs)
if [ "$packages" != "$packed" ] || [ "$packages" != "$installed" ]; then
  echo "Module unter src/Packages: $packages" >&2
  echo "Pakete im Image:           $packed" >&2
  echo "Beim Start installiert:    $installed" >&2
  docker logs "$name" >&2
  exit 1
fi
for request in "GET /api/snippets" "POST /api/bilder/convert" "GET /api/dateien" "POST /api/dokumente/pdf/merge"; do
  status=$(curl -s -o /dev/null -w '%{http_code}' -X "${request% *}" "$url${request#* }")
  if [ "$status" != 401 ]; then
    echo "$request antwortet ohne Anmeldung mit $status statt 401." >&2
    exit 1
  fi
done
# Hier und nicht beim Bauen, weil es ohne Schreibrecht und mit den Rechten der Toolbox laufen muss.
if ! docker exec "$name" qpdf --version >/dev/null; then
  echo "qpdf läuft im Image nicht." >&2
  exit 1
fi
# Ohne ihre Einstellung darf an beiden Ports nichts antworten. Den Port selbst nimmt Docker trotzdem an.
for closed in "8081 Mcp__AllowedNetworks" "8082 Share__Url"; do
  if curl -s -o /dev/null --max-time 2 "http://$(docker port "$name" "${closed% *}/tcp" | head -n 1)/"; then
    echo "Port ${closed% *} ist offen, obwohl ${closed#* } fehlt." >&2
    exit 1
  fi
done
# Am öffentlichen Port gibt es weder Anmeldung noch Zustand, auch nicht mit dem Namen der Toolbox.
open_url="http://$(docker port "$name-offen" 8082/tcp | head -n 1)"
for path in /login /health /api/me /; do
  status=""
  for _ in $(seq 30); do
    status=$(curl -s -o /dev/null -w '%{http_code}' --max-time 2 -H "Host: toolbox.example.com" "$open_url$path" || true)
    [ "$status" != 000 ] && break
    sleep 1
  done
  if [ "$status" != 404 ]; then
    echo "$path antwortet am öffentlichen Port mit $status statt 404." >&2
    docker logs "$name-offen" >&2
    exit 1
  fi
done
echo "Läuft: Kern und Module ($found $packages) sind bereit, ohne Anmeldung kommt 401, am öffentlichen Port 404."
