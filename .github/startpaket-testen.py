#!/usr/bin/env python3
"""Spielt das Startpaket in einem leeren Ordner durch: einrichten, zweiter Lauf, starten, bis zur Weiterleitung
an die Anmeldung. Statt Let's Encrypt stellt eine CA nur für diesen Test die Zertifikate aus.

Aufruf: python3 .github/startpaket-testen.py <toolbox-image> [--behalten]
Mit --behalten läuft danach alles weiter, zum Beispiel für einen Test im Browser.
"""
import os
import pathlib
import pty
import re
import select
import shutil
import subprocess
import sys
import tempfile
import time

IMAGE = sys.argv[1]
KEEP = "--behalten" in sys.argv
SOURCE = pathlib.Path(__file__).resolve().parent.parent / "startpaket" / "compose.yml"
DOMAIN = "startpaket.example.com"
USER = "anna"
PASSWORD = "Nur ein $Test' mit \"Umlaut\" ü"
PROJECT = "toolbox-startpaket-test"
SUBNET = "TOOLBOX_SUBNETZ=172.30.193.0/24"

OVERRIDE = f"""
services:
  toolbox:
    image: {IMAGE}
    pull_policy: missing
    platform: linux/amd64
    container_name: !reset null
    environment:
      SSL_CERT_FILE: /ca.crt
      Modules__Catalog: "false"
    volumes: ["./ca/ca.crt:/ca.crt:ro"]
  caddy:
    ports: !override ["127.0.0.1::443"]
    volumes: ["./ca:/ca:ro"]
    environment:
      GLOBAL: |
        {{
          local_certs
          skip_install_trust
          pki {{
            ca local {{
              root {{
                cert /ca/ca.crt
                key /ca/ca.key
              }}
            }}
          }}
        }}
    command: !override
      - sh
      - -c
      - |
        exec caddy run --config - --adapter caddyfile <<ENDE
        $$GLOBAL
        $$CADDYFILE
        ENDE
"""

folder = pathlib.Path(tempfile.mkdtemp(prefix="startpaket-")).resolve()
compose = ["docker", "compose", "-p", PROJECT, "-f", "compose.yml", "-f", "test.yml"]


def check(ok, message, details=""):
    if not ok:
        raise SystemExit(f"FEHLER: {message}\n{details}")
    print(f"ok: {message}", flush=True)


def run(*args, timeout=180):
    done = subprocess.run(args, cwd=folder, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, text=True, timeout=timeout)
    return done.returncode, done.stdout


def as_root(script):
    """Die Geheimnisse gehören den Containern, deshalb liest sie ein Container als root."""
    code, out = run("docker", "run", "--rm", "--network", "none", "-v", f"{folder}:/start", "-w", "/start",
                    "authelia/authelia:4.39", "sh", "-c", script)
    check(code == 0, "Dateien gelesen", out)
    return out


def snapshot():
    return as_root("find . -path ./ca -prune -o -type f -exec sha256sum {} + | sort -k 2;"
                   " find . -path ./ca -prune -o -exec stat -c '%n %a %u' {} + | sort")


def setup(*answers, prompts=()):
    """Führt "einrichten" an einem Terminal aus und beantwortet jede Frage, sobald sie dasteht."""
    pid, terminal = pty.fork()
    if pid == 0:
        os.chdir(folder)
        os.execvp("docker", [*compose, "run", "--rm", "einrichten"])
    out, pending, answered, end = b"", list(zip(prompts, answers)), 0, time.time() + 90
    while time.time() < end:
        if select.select([terminal], [], [], 0.2)[0]:
            try:
                data = os.read(terminal, 4096)
            except OSError:
                break
            if not data:
                break
            out += data
        if pending and pending[0][0].encode() in out[answered:]:
            answered = len(out)
            os.write(terminal, (pending.pop(0)[1] + "\n").encode())
    else:
        os.kill(pid, 9)
    code = os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1])
    text = out.decode(errors="replace")
    check(not pending, "alle Fragen kamen", text)
    return code, text


def request(url, port):
    host = url.split("/")[2]
    code, out = run("curl", "-sS", "--max-time", "10", "--cacert", "ca/ca.crt", "-D", "-",
                    "--connect-to", f"{host}:443:127.0.0.1:{port}", url)
    return out


def main():
    shutil.copy(SOURCE, folder / "compose.yml")
    (folder / "test.yml").write_text(OVERRIDE)
    # Eine vorhandene .env, absichtlich ohne Zeilenumbruch am Ende.
    (folder / ".env").write_text(SUBNET)
    (folder / "ca").mkdir()
    code, out = run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "30", "-subj",
                    "/CN=Startpaket Test", "-addext", "keyUsage=critical,keyCertSign,cRLSign",
                    "-keyout", "ca/ca.key", "-out", "ca/ca.crt")
    check(code == 0, "Test-CA erzeugt", out)
    (folder / "ca/ca.key").chmod(0o644)

    code, out = run("docker", "compose", "-f", "compose.yml", "config", "-q")
    check(code == 0 and not out.strip(), "compose.yml ist gültig", out)

    code, out = run(*compose, "up", "-d")
    _, logs = run(*compose, "logs", "einrichten")
    check(code != 0 and "Noch nicht eingerichtet" in logs, "ohne Einrichtung startet nichts", out + logs)
    run(*compose, "down")

    domain, right, name, first, second = (
        "Domain, zum Beispiel", "Stimmt das?", "Benutzername:", "mindestens 10 Zeichen", "wiederholen:")
    # "\x03" ist Strg+C.
    code, out = setup(DOMAIN, "", "\x03", prompts=(domain, right, name))
    check(code != 0 and not (folder / "daten/domain").exists() and (folder / ".env").read_text() == SUBNET,
          "Abbruch mit Strg+C ändert nichts", out)

    code, out = setup(
        "https://example.com", "192.168.1.5", "toolbox.lan", "falsch.example.com", "n", f" {DOMAIN.upper()} ", "",
        "Anna'", USER, "kurz", PASSWORD, "anders als eben", PASSWORD, PASSWORD,
        prompts=(domain, domain, domain, domain, right, domain, right, name, name, first, first, second, first, second))
    check(code == 0 and "Fertig." in out, "Einrichtung läuft durch", out)
    check(PASSWORD not in out and "kurz\r" not in out, "Passwort erscheint nicht am Terminal")
    secret = re.search(r"Schlüssel: ([A-Z2-7]+)", out)
    check(secret, "Schlüssel für den zweiten Faktor wird angezeigt", out)
    check((folder / ".env").read_text() == f"{SUBNET}\nTOOLBOX_DOMAIN={DOMAIN}\n", ".env behält ihren Inhalt")
    check((folder / "zweiter-faktor.png").read_bytes()[:4] == b"\x89PNG", "QR-Code liegt bereit")
    found = as_root("grep -rlF 'Nur ein $Test' . || true; ls -d .einrichten.* 2>/dev/null || true")
    check(not found.strip(), "kein Passwort und kein Rest in den Dateien", found)

    before = snapshot()
    code, out = setup()
    check(code == 0 and "nichts überschrieben" in out, "zweiter Lauf meldet die Einrichtung", out)
    check(snapshot() == before, "zweiter Lauf ändert keine Datei")

    (folder / ".env").write_text(SUBNET + "\n")
    code, out = setup()
    check(code == 0 and snapshot() == before, "verlorene Domain in .env kommt zurück", out)

    (folder / "daten").rename(folder / "weg")
    code, out = setup()
    check(code != 0 and "Sicherung" in out and not (folder / "daten").exists(),
          "ohne daten legt ein zweiter Lauf keine neuen Schlüssel an", out)
    (folder / "weg").rename(folder / "daten")

    code, out = run(*compose, "up", "-d", timeout=300)
    check(code == 0, "alles startet", out)
    port = run(*compose, "port", "caddy", "443")[1].strip().rsplit(":", 1)[1]
    answer = ""
    for _ in range(25):
        answer = request(f"https://toolbox.{DOMAIN}/login", port)
        if "302" in answer.split("\n")[0]:
            break
        time.sleep(1)
    # Die "request_uri" vergibt Authelia erst, wenn Secret, Zertifikat und Rücksprungadresse stimmen.
    check(f"https://auth.{DOMAIN}/api/oidc/" in answer and "request_uri=urn" in answer,
          "Toolbox leitet an die Anmeldung weiter", answer + run(*compose, "logs", "--tail", "30")[1])
    location = re.search(r"(?im)^location: (\S+)", answer)[1]
    answer = request(location, port)
    check(re.search(rf"(?im)^location: https://auth\.{re.escape(DOMAIN)}/\S*flow=openid_connect", answer),
          "Authelia nimmt den Client an", answer)
    if KEEP:
        print(f"Läuft in {folder}\nPort {port}, Nutzer {USER}, Passwort {PASSWORD}, Schlüssel {secret[1]}")


try:
    main()
except BaseException:
    KEEP = False
    raise
finally:
    if not KEEP:
        run(*compose, "down", "-v", "--remove-orphans")
        # Die Dateien gehören den Containern.
        run("docker", "run", "--rm", "-v", f"{folder}:/start", "authelia/authelia:4.39", "sh", "-c",
            "rm -rf /start/* /start/.[!.]*")
        shutil.rmtree(folder, ignore_errors=True)
