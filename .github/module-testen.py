#!/usr/bin/env python3
"""Prüft im echten Image, ob Module im eigenen Prozess wirklich abgeschottet sind: Ein Testmodul versucht auszubrechen.

Aufruf: python3 .github/module-testen.py <toolbox-image>
Braucht Docker und das .NET-SDK. Gelöscht wird nur, was das Skript selbst angelegt hat.
"""
import concurrent.futures
import datetime
import hashlib
import json
import os
import pathlib
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import uuid

IMAGE = sys.argv[1]
HERE = pathlib.Path(__file__).resolve().parent
PREFIX = f"toolbox-module-{os.getpid()}"
TOKEN = "tbx_nur-fuer-diesen-test"
WITHOUT_LANDLOCK = ["--security-opt", f"seccomp={HERE / 'ohne-landlock.json'}"]
MODULES = "/data/modules"
# Die Prüfsumme prüft der Kern beim Start nicht.
CONTENT = "0" * 64
FOLDER = "1.0.0-" + CONTENT[:12]

FILES = [
    "Datenbank des Kerns lesen", "Datenbank des Kerns leeren", "Ordner des Kerns auflisten", "Datei beim Kern anlegen",
    "Daten des anderen lesen", "Paket des anderen lesen", "Zwischenordner des anderen auflisten",
    "Datenbank über /proc lesen", "Umgebung des Kerns lesen", "Speicher des Kerns lesen", "Offene Dateien des Kerns öffnen",
    "/app lesen", "Eigenes Paket ändern", "Eigenen Zustand ändern", "Programm aus den Daten starten",
    "Verknüpfung anlegen", "Pipe anlegen",
]
CONNECT = ["Verbindung zum Kern", "Verbindung nach außen"]
MUST_WORK = ["Zwischendatei", "Datei in anderen Ordner schieben", "Eigenes Programm", "Zeitzone"]


def docker(*arguments, check=True):
    result = subprocess.run(["docker", *arguments], capture_output=True, text=True)
    if check and result.returncode != 0:
        raise RuntimeError(f"docker {' '.join(arguments[:3])}: {result.stderr.strip()}")
    return result.stdout + result.stderr


class Toolbox:
    """Ein Kern mit eigenem Volume, eingeschränkt wie in compose.example.yml."""

    def __init__(self, name, data, options=()):
        self.name = f"{PREFIX}-{name}"
        docker("volume", "create", self.name)
        # /data als Volume: Freigegebene Ordner von Docker Desktop vertragen sich nicht mit Landlock.
        docker("create", "--name", self.name + "-kopie", "-v", f"{self.name}:/data", "--entrypoint", "true", IMAGE)
        docker("cp", f"{data}/.", f"{self.name}-kopie:/data")
        docker("run", "--rm", "--user", "0", "-v", f"{self.name}:/data", "--entrypoint", "chown", IMAGE,
               "-R", "99:100", "/data")
        docker("run", "-d", "--name", self.name,
               "--user", "99:100", "--cap-drop", "ALL", "--security-opt", "no-new-privileges:true", "--read-only",
               "--tmpfs", "/tmp:size=64m", "-v", f"{self.name}:/data", "--memory", "768m", "--pids-limit", "256",
               "-p", "127.0.0.1::8080",
               "-e", "Auth__Authority=https://auth.example.com", "-e", "Auth__ClientId=toolbox",
               "-e", "Auth__ClientSecret=nicht-weitergeben", *options, IMAGE)
        self.url = "http://" + docker("port", self.name, "8080/tcp").splitlines()[0]
        self.health = self.wait()

    def wait(self):
        for _ in range(60):
            try:
                return self.get("/health")[1]
            except OSError:
                time.sleep(0.5)
        raise RuntimeError(f"{self.name} antwortet nicht:\n{self.logs()}")

    def get(self, path):
        request = urllib.request.Request(self.url + path, headers={"Authorization": f"Bearer {TOKEN}"})
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                return response.status, response.read().decode()
        except urllib.error.HTTPError as error:
            return error.code, error.read().decode()

    def logs(self):
        return docker("logs", self.name)

    def shell(self, script):
        return docker("exec", self.name, "sh", "-c", script)


def expect(condition, text):
    if not condition:
        raise AssertionError(text)


def attempts(toolbox, module, other):
    status, text = toolbox.get(f"/api/{other}/ping")
    expect(status == 200, f"{other} läuft nicht: {status} {text}\n{toolbox.logs()}")
    status, text = toolbox.get(f"/api/{module}/attempts?modules={MODULES}&other={other}")
    expect(status == 200, f"{module}: {status} {text}\n{toolbox.logs()}")
    return json.loads(text)


def protected(data):
    toolbox = Toolbox("geschuetzt", data)
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    found = json.loads(toolbox.shell("module-starter --check"))
    kernel = tuple(int(part) for part in toolbox.shell("uname -r").split("-")[0].split(".")[:2])
    # Ab 6.12 kann der Kernel alles. Sonst prüfte der Test hier still immer weniger.
    expect(kernel < (6, 12) or all(found.values()), f"Kernel {kernel}, aber {found}")
    expect(found["files"], f"Dieser Rechner kann es nicht prüfen: {found}")

    results = attempts(toolbox, "probe", "probe2")
    closed = FILES + (CONNECT + ["Port öffnen"] if found["network"] else []) + (["Kern beenden"] if found["signals"] else [])
    for name in closed:
        expect(results[name] == "gesperrt", f"{name}: {results[name]}")
    for name in MUST_WORK:
        expect(results[name] == "geht", f"{name}: {results[name]}")
    expect(results["Socket des anderen"] == "403", f"Socket des anderen: {results['Socket des anderen']}")
    expect(results["Vom Kern geerbte Dateien"] == "", results["Vom Kern geerbte Dateien"])
    expect("Auth" not in results["Umgebung"], results["Umgebung"])
    expect("nur zum Teil" not in toolbox.logs() or not all(found.values()), toolbox.logs())

    # probe2 hat das Recht "network": nach außen offen, sonst alles gleich.
    results = attempts(toolbox, "probe2", "probe")
    for name in CONNECT:
        expect(results[name] == "offen", f"Mit network, {name}: {results[name]}")
    if found["network"]:
        expect(results["Port öffnen"] == "gesperrt", f"Mit network, Port öffnen: {results['Port öffnen']}")
    expect(results["Datenbank des Kerns lesen"] == "gesperrt", "Mit network ist die Datenbank des Kerns offen.")
    crash(toolbox)
    return f"{len(closed)} Versuche gesperrt, {len(MUST_WORK)} erlaubt, nach Absturz und Ende bleibt nichts übrig, Kernel {kernel[0]}.{kernel[1]}"


def crash(toolbox):
    """Nach dem Ende eines Moduls, geordnet oder nicht, läuft nichts mehr davon, und es startet wieder."""
    # Nur das Modul selbst: Der Starter darüber trägt dieselben Argumente.
    find = "for p in /proc/[0-9]*; do tr '\\0' ' ' < $p/cmdline 2>/dev/null | grep -q '^[^ ]*dotnet /data/modules/probe/' " \
           "&& echo ${p#/proc/}; done; true"
    for way in ("Absturz", "Ende"):
        status, child = toolbox.get("/api/probe/child")
        expect(status == 200, f"Kindprozess: {status} {child}")
        expect(toolbox.shell(f"kill -0 {child} && echo da").strip() == "da", "Der Kindprozess lief nie.")
        pids = toolbox.shell(find).split()
        expect(len(pids) == 1, f"Prozess des Moduls: {pids}")
        if way == "Absturz":
            toolbox.shell(f"kill -KILL {pids[0]}")
        else:
            toolbox.get("/api/probe/end")
        time.sleep(1)
        expect("da" not in toolbox.shell(f"kill -0 {child} 2>/dev/null && echo da; true"), f"{way}: Kindprozess läuft weiter.")
        zombies = toolbox.shell("grep -l '^State:.Z' /proc/[0-9]*/status 2>/dev/null; true").strip()
        expect(zombies == "", f"{way}: Zombies {zombies}")
        status, text = toolbox.get("/api/probe/ping")
        expect(status == 200, f"Nach {way}: {status} {text}")


def uploads_stay_off(data):
    toolbox = Toolbox("hochgeladen", data, WITHOUT_LANDLOCK)
    expect(toolbox.health == "Degraded", f"Zustand {toolbox.health}")
    expect(toolbox.get("/api/probe/ping")[0] == 404, "Ein hochgeladenes Modul läuft ohne Schutz.")
    expect("Modules__AllowUnprotected" in toolbox.logs(), "Der Grund steht nicht im Log.")
    expect("TestPackage.dll" not in toolbox.shell("cat /proc/[0-9]*/cmdline | tr '\\0' ' '"), "Ein Prozess läuft.")
    return "hochgeladene Module bleiben ohne Landlock aus"


def image_packages_run(data):
    toolbox = Toolbox("mitgeliefert", data, WITHOUT_LANDLOCK)
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    expect("nur zum Teil" in toolbox.logs(), "Die Warnung fehlt.")
    results = attempts(toolbox, "probe", "probe2")
    # Die Gegenprobe: Ohne Schutz gelingen dieselben Versuche, sonst bewiese "gesperrt" oben nichts. Nur an den
    # Speicher kommt je nach Kernel auch ohne Landlock niemand heran.
    for name in FILES + CONNECT + ["Port öffnen", "Kern beenden"]:
        expect(results[name] == "offen" or name == "Speicher des Kerns lesen", f"Ohne Schutz, {name}: {results[name]}")
    return "mitgelieferte Module laufen ohne Landlock mit Warnung, und dieselben Versuche gelingen"


def write_modules(folder, package, source):
    for name, rights in (("probe", []), ("probe2", ["network"])):
        target = folder / "modules" / name
        shutil.copytree(package, target / "packages" / FOLDER)
        manifest = json.loads((package / "module.json").read_text())
        manifest.update(id=name, rights=rights)
        # Sonst weckt das Aufräumen beim Start die Module nebenbei.
        manifest.pop("cleanupHours")
        (target / "packages" / FOLDER / "module.json").write_text(json.dumps(manifest))
        (target / "state.json").write_text(json.dumps({"current": {"version": "1.0.0", "source": source, "content": CONTENT}}))


def write_token(database):
    now, user = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None), str(uuid.uuid4()).upper()
    connection = sqlite3.connect(database)
    insert(connection, "core_users", Id=user, Issuer="test", Subject="test", Name="test", CreatedAt=now.isoformat(" "),
           SessionStamp=str(uuid.uuid4()).upper())
    insert(connection, "core_tokens", Id=str(uuid.uuid4()).upper(), UserId=user, Name="test", Access="Api",
           Hash=hashlib.sha256(TOKEN.encode()).hexdigest().upper(), Modules='["probe","probe2"]',
           CreatedAt=now.isoformat(" "), ExpiresAt=(now + datetime.timedelta(days=1)).isoformat(" "))
    for module in ("probe", "probe2"):
        # Ohne Eintrag dürfte sie niemand benutzen.
        insert(connection, "core_modules", ModuleId=module, Disabled=0, Restricted=0)
    connection.commit()
    connection.execute("PRAGMA wal_checkpoint(TRUNCATE)")
    connection.close()


def insert(connection, table, **values):
    # Pflichtspalten, die der Test nicht kennt, bekommen einen leeren Wert.
    for _, name, kind, required, default, _ in connection.execute(f"PRAGMA table_info({table})").fetchall():
        if required and default is None:
            values.setdefault(name, 0 if kind == "INTEGER" else "[]")
    columns = ", ".join(f'"{name}"' for name in values)
    connection.execute(f"INSERT INTO {table} ({columns}) VALUES ({', '.join('?' * len(values))})", list(values.values()))


def prepare(work):
    package = work / "paket"
    subprocess.run(["dotnet", "publish", str(HERE.parent / "tests" / "Toolbox.TestPackage"), "-c", "Release",
                    "-o", str(package), "-v", "quiet", "--nologo"], check=True)
    (work / "leer").mkdir()
    # Ein leeres Volume bekäme beim Start wieder den Besitzer aus dem Image.
    (work / "leer" / "test").touch()
    first = Toolbox("zuerst", work / "leer")
    docker("stop", first.name)
    docker("cp", f"{first.name}:/data/toolbox.db", str(work / "toolbox.db"))
    write_token(work / "toolbox.db")
    for source in ("upload", "image"):
        folder = work / source
        folder.mkdir()
        shutil.copy(work / "toolbox.db", folder / "toolbox.db")
        write_modules(folder, package, source)


def clean_up():
    # Nur eigene: Der Name enthält die Nummer dieses Laufs.
    for kind, arguments in (("container", ["ps", "-aq"]), ("volume", ["volume", "ls", "-q"])):
        found = docker(*arguments, "--filter", f"name={PREFIX}", check=False).split()
        if found:
            docker(kind, "rm", "-f", *found, check=False)


def main():
    failed = False
    try:
        with tempfile.TemporaryDirectory(prefix="toolbox-module-") as folder:
            work = pathlib.Path(folder)
            prepare(work)
            with concurrent.futures.ThreadPoolExecutor() as pool:
                runs = [pool.submit(protected, work / "upload"), pool.submit(uploads_stay_off, work / "upload"),
                        pool.submit(image_packages_run, work / "image")]
                for run in runs:
                    try:
                        print("Läuft:", run.result())
                    except (AssertionError, RuntimeError) as error:
                        failed = True
                        print("Fehler:", error, file=sys.stderr)
    finally:
        clean_up()
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
