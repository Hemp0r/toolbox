#!/usr/bin/env bash
# Tests aus Toolbox.Tests und Toolbox.Browser.Tests unter Linux mit knapper Rechenzeit, wie im CI. Aufruf im Hauptordner:
#   bash .claude/skills/wackelnde-tests/scripts/linux.sh -c 1 -n 3 LanguageTests
#   -c Prozessorkerne (sonst 2), -n Durchgänge nacheinander (sonst 1), dann die Testklassen
# Nimmt den Stand im Ordner, auch nicht Eingechecktes. Braucht Docker. Danach aufräumen: docker rmi toolbox:linuxtests
set -uo pipefail
ungueltig() { echo "ZÄHLT NICHT: $1"; exit 2; }

[ -f Toolbox.slnx ] || ungueltig "Bitte im Hauptordner des Repositorys aufrufen."
kerne=2; runden=1
while getopts "c:n:" o; do case $o in c) kerne=$OPTARG ;; n) runden=$OPTARG ;; *) exit 2 ;; esac; done
shift $((OPTIND - 1))
[ $# -gt 0 ] || ungueltig "Welche Testklassen?"

kern=(); browser=()
for name in "$@"; do
    datei=$(grep -rlE --include='*.cs' --exclude-dir=bin --exclude-dir=obj "class $name\b" tests/Toolbox.Tests tests/Toolbox.Browser.Tests | head -1)
    case "$datei" in
        tests/Toolbox.Tests/*) kern+=(--filter-class "*.$name") ;;
        tests/Toolbox.Browser.Tests/*) browser+=(--filter-class "*.$name") ;;
        *) ungueltig "Eine Testklasse \"$name\" gibt es in Toolbox.Tests und Toolbox.Browser.Tests nicht." ;;
    esac
done

TMPDIR=${TMPDIR:-/tmp}
ordner=$(mktemp -d "${TMPDIR%/}/tbl.XXXXXX")
mkdir "$ordner/quelle"
trap 'rm -rf "$ordner/quelle"' EXIT
# .dockerignore gilt nur für das Image der Toolbox und ließe die Tests weg.
{ git ls-files --recurse-submodules -z -- . ':!.dockerignore'; git ls-files -o --exclude-standard -z; } | while IFS= read -r -d '' f; do [ -f "$f" ] && printf '%s\0' "$f"; done |
    tar --null -T - -cf - | tar -xf - -C "$ordner/quelle"
# Ohne root: root darf Dateien lesen, an denen die Tests scheitern sollen.
cat > "$ordner/quelle/Dockerfile.linuxtests" <<'D'
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS sdk
FROM ubuntu:24.04
COPY --from=sdk /usr/share/dotnet /usr/share/dotnet
ENV PATH=/usr/share/dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 AVALONIA_TELEMETRY_OPTOUT=1 PLAYWRIGHT_BROWSERS_PATH=/browser
RUN apt-get update -q && apt-get install -yq --no-install-recommends ca-certificates curl libatomic1 libicu74 qpdf >/dev/null
RUN useradd -m tester && mkdir /browser /r && chown tester /browser /r
WORKDIR /r
USER tester
COPY --chown=tester . .
RUN for p in Toolbox.Tests Toolbox.Browser.Tests; do dotnet build -c Release tests/$p > /tmp/bau.log 2>&1 || { grep error /tmp/bau.log | sort -u; exit 1; }; done
USER root
RUN D=tests/Toolbox.Browser.Tests/bin/Release/net11.0/.playwright; $(ls $D/node/linux-*/node) $D/package/cli.js install --with-deps webkit chromium >/dev/null
USER tester
D
docker build -f "$ordner/quelle/Dockerfile.linuxtests" -t toolbox:linuxtests "$ordner/quelle" > "$ordner/bau.log" 2>&1 ||
    { grep -E "error|ERROR" "$ordner/bau.log" | head -20; ungueltig "Das Image ließ sich nicht bauen. Log: $ordner/bau.log"; }

schlecht=0
lauf() {
    local runde=$1 projekt=$2; shift 2
    local log="$ordner/$projekt-$runde.log" ende zahl
    docker run --rm --name "toolbox-linuxtests-$$-$runde-$projekt" --cpus "$kerne" --memory 4g --ipc=host toolbox:linuxtests \
        dotnet test --no-build -c Release --project "tests/$projekt" "$@" --output Detailed 2>&1 | grep -av '^{"EventId' > "$log"
    ende=${PIPESTATUS[0]}
    zahl=$(awk '/^  total:/{n=$2} END{print n+0}' "$log")
    echo "== $projekt, Durchgang $runde, $kerne Kerne: $zahl Tests, Ende $ende"
    grep -aE "^failed " "$log" | sed 's/Toolbox\.[A-Za-z.]*Tests\.//' | cut -c1-200
    grep -aE "^  (Assert|Expected|Actual|.*Exception ?:)" "$log" | cut -c1-240 | head -20
    if [ "$ende" -ne 0 ] || [ "$zahl" -eq 0 ]; then schlecht=1; fi
}
for ((r = 1; r <= runden; r++)); do
    [ ${#kern[@]} -eq 0 ] || lauf $r Toolbox.Tests "${kern[@]}"
    [ ${#browser[@]} -eq 0 ] || lauf $r Toolbox.Browser.Tests "${browser[@]}"
done
echo "Logs: $ordner"
[ $schlecht -eq 0 ] && echo "GRÜN" || { echo "ROT oder unvollständig"; exit 1; }
