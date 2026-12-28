#!/usr/bin/env bash
# Lädt die Module, die mit der Toolbox kommen: genau die Pakete aus module.sha256, aus den Releases von toolbox-module.
# Was schon stimmt, bleibt liegen. Was nicht in der Liste steht, kommt weg.
# Aufruf: bash src/Packages/laden.sh <ordner>
set -euo pipefail

liste=$(cd "$(dirname "$0")" && pwd)/module.sha256
releases=https://github.com/Hemp0r/toolbox-module/releases/download
ziel=${1:?Der Ordner fehlt.}

# Auf manchem Mac heißt das Programm anders.
summe() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi; }
stimmt() { [ -f "$1" ] && [ "$(summe < "$1" | cut -d' ' -f1)" = "$2" ]; }

mkdir -p "$ziel"
while read -r erwartet datei; do
    stimmt "$ziel/$datei" "$erwartet" && continue
    # Erst unter anderem Namen: Zwei Läufe zugleich sehen nie ein halbes Paket.
    neu="$ziel/.$datei.$$"
    curl -fsSL --retry 5 --retry-all-errors --connect-timeout 20 -o "$neu" "$releases/modul-${datei%.zip}/$datei"
    if ! stimmt "$neu" "$erwartet"; then
        rm -f "$neu"
        echo "$datei hat nicht die Prüfsumme aus $liste." >&2
        exit 1
    fi
    mv "$neu" "$ziel/$datei"
done < "$liste"
for datei in "$ziel"/*.zip; do
    grep -qF "  $(basename "$datei")" "$liste" || rm -f "$datei"
done
