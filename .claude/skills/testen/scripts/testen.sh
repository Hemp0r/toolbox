#!/usr/bin/env bash
# Baut und testet so, dass "grün" auch etwas heißt. Aufruf im Hauptordner des Repositorys:
#   bash .claude/skills/testen/scripts/testen.sh                          alle Tests, in Teilen gleichzeitig
#   bash .claude/skills/testen/scripts/testen.sh TokenTests KitTests  nur diese Klassen, das Projekt findet es selbst
#   bash .claude/skills/testen/scripts/testen.sh -n 5 TokenTests          fünfmal nacheinander
# Ende: 0 grün, 1 rot, 2 Bau oder Aufruf falsch, 3 Lauf zählt nicht
set -uo pipefail

ungueltig() { echo "ZÄHLT NICHT: $1"; exit "${2:-3}"; }

[ -f Toolbox.slnx ] || ungueltig "Bitte im Hauptordner des Repositorys aufrufen." 2
runden=1
if [ "${1:-}" = "-n" ]; then
    case "${2:-}" in ''|*[!0-9]*|0) ungueltig "Nach -n fehlt die Zahl der Durchgänge." 2 ;; esac
    runden=$2; shift 2
fi

# Alles, was git kennt oder neu ist. Ändert es sich während des Laufs, war nicht klar, welcher Stand geprüft wurde.
stand() { { git rev-parse HEAD; git diff HEAD --binary; git ls-files -o --exclude-standard -z | xargs -0 shasum; } 2>/dev/null | shasum; }

# Erst alle Namen prüfen: Ein Tippfehler soll keinen Bau kosten und schon gar nicht grün aussehen.
klassen=()
for name in "$@"; do
    datei=$(grep -rlE --include='*.cs' --exclude-dir=bin --exclude-dir=obj "class $name\b" tests $(ls -d toolbox/tests 2>/dev/null) | head -1)
    [ -n "$datei" ] || ungueltig "Eine Testklasse \"$name\" gibt es nicht." 2
    klassen+=("$(basename "$(dirname "$datei")"):$name")
done

TMPDIR=${TMPDIR:-/tmp}
ordner=$(mktemp -d "${TMPDIR%/}/tbx.XXXXXX")
vorher=$(stand)
if ! dotnet build -c Release > "$ordner/bau.log" 2>&1; then
    grep -E "error" "$ordner/bau.log" | sort -u | sed "s#$PWD/##g" | head -30
    ungueltig "Der Bau ist gescheitert, getestet wurde nichts. Log: $ordner/bau.log" 2
fi

nr=0
# teil <Name> <Projekt> <Filter…>: eigener Prozess, eigener Temp-Ordner. Sonst stören sich die Teile gegenseitig.
teil() {
    local name=$1 projekt=$2; shift 2
    nr=$((nr + 1))
    local log="$ordner/$nr.log" temp="$ordner/t$nr"
    mkdir "$temp"
    {
        TMPDIR="$temp/" dotnet test -c Release --no-build --project "tests/$projekt" "$@" > "$log.alles" 2>&1
        local ende=$?
        # Die Zeilen des Kerns stören beim Auswerten. Warnungen und Fehler daraus bleiben daneben liegen.
        grep -av '^{"EventId' "$log.alles" > "$log"
        grep -aE '^{"EventId.*"LogLevel":"(Warning|Error|Critical)"' "$log.alles" > "$log.kern"
        rm -f "$log.alles"
        echo "$ende $name" > "$log.ende"
        rm -rf "$temp"
    } &
}

# Der letzte Teil je Projekt ist immer "alles andere". So fehlt nie eine Klasse, die später dazukommt.
alles() {
    local kern=Toolbox.Tests web=Toolbox.Tests.WebsiteTests browser=Toolbox.Browser.Tests gruppe buchstabe filter
    local rest=(--filter-not-class "$web")
    for gruppe in "A B" "C" "D E F G H" "I J K L N O P Q R" "M" "S"; do
        filter=()
        for buchstabe in $gruppe; do
            filter+=(--filter-class "$kern.$buchstabe*"); rest+=(--filter-not-class "$kern.$buchstabe*")
        done
        teil "Kern $gruppe" $kern --max-threads 3 "${filter[@]}"
    done
    teil "Kern Rest" $kern --max-threads 3 "${rest[@]}"
    filter=(); rest=()
    for buchstabe in A B C D E F G H I J K L; do
        filter+=(--filter-method "$web.$buchstabe*"); rest+=(--filter-not-method "$web.$buchstabe*")
    done
    teil "Kern WebsiteTests 1" $kern --max-threads 3 "${filter[@]}"
    teil "Kern WebsiteTests 2" $kern --max-threads 3 --filter-class "$web" "${rest[@]}"
    teil "Webseite" Toolbox.Web.Tests
    teil "Desktop" Toolbox.Desktop.Tests
    teil "Browser S" $browser --filter-class "$browser.S*"
    teil "Browser Rest" $browser --filter-not-class "$browser.S*"
}

# Das Repository der Module benutzt dieses Skript auch und teilt seine Tests anders auf.
if [ -f tests/teile.sh ]; then . tests/teile.sh; fi

runde=0
while [ $runde -lt "$runden" ]; do
    runde=$((runde + 1))
    if [ ${#klassen[@]} -eq 0 ]; then
        alles
    else
        for projekt in $(printf '%s\n' "${klassen[@]}" | cut -d: -f1 | sort -u); do
            filter=()
            for k in "${klassen[@]}"; do [ "${k%%:*}" = "$projekt" ] && filter+=(--filter-class "*.${k#*:}"); done
            teil "$projekt $runde" "$projekt" "${filter[@]}"
        done
    fi
    wait
done

summe=0; rot=0; leer=""
i=0
while [ $i -lt $nr ]; do
    i=$((i + 1)); log="$ordner/$i.log"
    read -r ende name < "$log.ende"
    zahl=$(awk '/^  total:/{n=$2} END{print n+0}' "$log"); falsch=$(awk '/^  failed:/{n=$2} END{print n+0}' "$log")
    summe=$((summe + zahl)); rot=$((rot + falsch))
    dauer=$(sed -n 's/^  duration: //p' "$log" | tail -1)
    echo "$name: $zahl Tests, $falsch rot, ${dauer:-abgebrochen}"
    if [ "$zahl" -eq 0 ]; then leer="$leer \"$name\""
    elif [ "$ende" -ne 0 ] && [ "$falsch" -eq 0 ]; then leer="$leer \"$name\" (Ende $ende)"; fi
    # Auch grüne Tests schreiben Ausnahmen ins Log. Gezeigt wird nur, was zu einem roten gehört.
    [ "$falsch" -gt 0 ] && grep -aE "^failed|^  (Assert|Expected|Actual|String|Not found|.*Exception ?:)| in /.*cs:line" "$log" | sed "s#$PWD/##g" | cut -c1-260 | head -40
    [ "$falsch" -gt 0 ] && [ -s "$log.kern" ] && echo "  Warnungen und Fehler des Kerns: $log.kern"
done
echo "Logs: $ordner"
[ "$vorher" = "$(stand)" ] || ungueltig "Während des Laufs haben sich Dateien geändert. Noch einmal."
[ -z "$leer" ] || ungueltig "Ohne vollständiges Ergebnis:$leer."
[ $rot -eq 0 ] || { echo "ROT: $rot von $summe Tests"; exit 1; }
echo "GRÜN: $summe Tests"
