#!/usr/bin/env bash
# Startet ein Image so abgesichert wie in compose.example.yml und wartet, bis Kern und Module laufen.
# Aufruf: bash .github/image-testen.sh <image>
set -euo pipefail

name="toolbox-test-$$"
trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT

# Authelia muss dafür nicht erreichbar sein, erst eine Anmeldung fragt dort nach.
docker run -d --name "$name" \
  --user 99:100 --cap-drop ALL --security-opt no-new-privileges:true --read-only \
  --tmpfs /tmp:size=64m --tmpfs /data:uid=99,gid=100 --memory 768m --pids-limit 256 \
  -p 127.0.0.1::8080 -p 127.0.0.1::8081 \
  -e Auth__Authority=https://auth.example.com -e Auth__ClientId=toolbox -e Auth__ClientSecret=test \
  "$1" >/dev/null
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
  basename "$project" .csproj | sed 's/^Toolbox\.//' | tr '[:upper:]' '[:lower:]'
done | LC_ALL=C sort | xargs)
found=$(docker exec "$name" ls /app/modules | LC_ALL=C sort | xargs)
if [ "$expected" != "$found" ]; then
  echo "Module unter src/Modules: $expected" >&2
  echo "Module im Image:          $found" >&2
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
# Ohne Mcp__AllowedNetworks darf an 8081 nichts antworten. Den Port selbst nimmt Docker trotzdem an.
if curl -s -o /dev/null --max-time 2 "http://$(docker port "$name" 8081/tcp | head -n 1)/"; then
  echo "Port 8081 ist offen, obwohl Mcp__AllowedNetworks fehlt." >&2
  exit 1
fi
echo "Läuft: Kern und Module ($found) sind bereit, ohne Anmeldung kommt 401."
