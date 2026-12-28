#!/usr/bin/env python3
"""Prüft im echten Image, ob Module im eigenen Prozess wirklich abgeschottet sind: Ein Testmodul versucht auszubrechen.
Danach dasselbe Modul als Paket: hochladen, installieren, und ein Update, bei dem mittendrin der Strom ausfällt.
Und Snippets, das mit dem Image kommt.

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
import zipfile

import anmeldung

IMAGE = sys.argv[1]
HERE = pathlib.Path(__file__).resolve().parent
PREFIX = f"toolbox-module-{os.getpid()}"
TOKEN = "tbx_nur-fuer-diesen-test"
WITHOUT_LANDLOCK = ["--security-opt", f"seccomp={HERE / 'ohne-landlock.json'}"]
MODULES = "/data/modules"
PART = 8_000_000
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
               "-e", "Auth__ClientSecret=nicht-weitergeben", "-e", "Modules__Catalog=false", *options, IMAGE)
        self.ready()

    def ready(self):
        # Nach jedem Start ein anderer Port.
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
    expect("only isolates modules in part" not in toolbox.logs() or not all(found.values()), toolbox.logs())

    # probe2 hat das Recht "network": nach außen offen, sonst alles gleich.
    results = attempts(toolbox, "probe2", "probe")
    for name in CONNECT:
        expect(results[name] == "offen", f"Mit network, {name}: {results[name]}")
    if found["network"]:
        expect(results["Port öffnen"] == "gesperrt", f"Mit network, Port öffnen: {results['Port öffnen']}")
    expect(results["Datenbank des Kerns lesen"] == "gesperrt", "Mit network ist die Datenbank des Kerns offen.")
    crash(toolbox)
    return f"{len(closed)} Versuche gesperrt, {len(MUST_WORK)} erlaubt, nach Absturz und Ende bleibt nichts übrig, Kernel {kernel[0]}.{kernel[1]}"


def zombies(toolbox):
    """Prozesse, die niemand abholt. Bis das geschieht, ist jeder beendete Prozess kurz einer, auch die Befehle dieses Skripts."""
    def now():
        return set(toolbox.shell("grep -l '^State:.Z' /proc/[0-9]*/status 2>/dev/null; true").split())
    found = now()
    if found:
        time.sleep(1)
        found &= now()
    return sorted(found)


def crash(toolbox):
    """Nach dem Ende eines Moduls, geordnet oder nicht, läuft nichts mehr davon, und es startet wieder."""
    # Nur das Modul selbst: Der Starter darüber trägt dieselben Argumente.
    # "2>/dev/null" steht vor der Datei: Endet ein Prozess gerade, käme sonst die Meldung der Shell als Ergebnis zurück.
    find = "for p in /proc/[0-9]*; do tr '\\0' ' ' 2>/dev/null < $p/cmdline | grep -q '^[^ ]*dotnet /data/modules/probe/' " \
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
        expect(not (left := zombies(toolbox)), f"{way}: Zombies {left}")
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
    expect("only isolates modules in part" in toolbox.logs(), "Die Warnung fehlt.")
    results = attempts(toolbox, "probe", "probe2")
    # Die Gegenprobe: Ohne Schutz gelingen dieselben Versuche, sonst bewiese "gesperrt" oben nichts. Nur an den
    # Speicher kommt je nach Kernel auch ohne Landlock niemand heran.
    for name in FILES + CONNECT + ["Port öffnen", "Kern beenden"]:
        expect(results[name] == "offen" or name == "Speicher des Kerns lesen", f"Ohne Schutz, {name}: {results[name]}")
    return "mitgelieferte Module laufen ohne Landlock mit Warnung, und dieselben Versuche gelingen"


class Browser:
    """Ein angemeldeter Browser, meist der eines Admins auf der Seite „Module“."""

    def __init__(self, toolbox, login, name="anna", admin=True):
        self.toolbox = toolbox
        self.cookie = login.cookie(toolbox.url.removeprefix("http://"), name)
        if admin:
            toolbox.shell(f"toolbox user admin {name}")

    def call(self, method, path, body=None, kind="application/octet-stream"):
        data = json.dumps(body).encode() if isinstance(body, dict) else body
        request = urllib.request.Request(self.toolbox.url + "/api/" + path, data, method=method, headers={
            "Cookie": self.cookie, "Origin": self.toolbox.url,
            "Content-Type": "application/json" if isinstance(body, dict) else kind})
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                return json.loads(response.read() or b"null")
        except urllib.error.HTTPError as error:
            raise AssertionError(f"{method} {path}: {error.code} {error.read().decode()}\n{self.toolbox.logs()}")

    def upload(self, file):
        """Lädt in Teilen hoch und gibt die Prüfsumme zurück, die der Admin bestätigt."""
        data = file.read_bytes()
        path = f"modules/uploads/{self.call('POST', 'modules/uploads', {'size': len(data)})['id']}"
        for offset in range(0, len(data), PART):
            self.call("PUT", f"{path}?offset={offset}", data[offset:offset + PART])
        preview = self.call("POST", f"{path}/check")
        expect(preview["error"] is None, f"{file.name}: {preview['error']}")
        return preview["content"]

    def job(self, reached):
        for _ in range(1200):
            job = self.call("GET", "modules/admin")["job"]
            if job and (reached(job) or job["done"]):
                return job
            time.sleep(0.05)
        raise AssertionError(f"Der Auftrag wird nicht fertig: {job}\n{self.toolbox.logs()}")

    def finish(self):
        job = self.job(lambda job: job["done"])
        expect(job["error"] is None, f"{job}\n{self.toolbox.logs()}")

    def version(self):
        return next(module for module in self.call("GET", "modules/admin")["modules"] if module["id"] == "probe")["package"]["version"]

    def page(self):
        """Die Webseite des Moduls, wie der iframe sie lädt: mit Ticket und ohne Cookie. Zurück kommt ihr Pfad."""
        path = self.call("GET", "modules/probe/page")["url"]
        url = self.toolbox.url + path
        for file, kind in ((url, "text/html"), (url.rsplit("/", 1)[0] + "/_toolbox/v1/sdk.js", "text/javascript"),
                           (url.rsplit("/", 1)[0] + "/kit/kit.js", "text/javascript")):
            with urllib.request.urlopen(file, timeout=60) as response:
                policy = response.headers["Content-Security-Policy"]
                expect(response.headers["Content-Type"].startswith(kind) and response.read(), f"{kind}: {response.headers}")
                expect(policy.startswith("sandbox allow-scripts") and "connect-src 'none'" in policy
                       and "allow-same-origin" not in policy, f"CSP der Modulseite: {policy}")
        return path

    def notes(self):
        return [note["text"] for note in self.call("GET", "probe/notes")]


def update_survives_power_cut(work, login):
    toolbox = Toolbox("installiert", work / "leer", ["-e", "Modules__AllowUpload=true", *login.options()])
    admin = Browser(toolbox, login)
    rules = {"enabled": True, "everyone": True, "users": [], "groups": []}
    admin.call("POST", "modules/probe/install", {"content": admin.upload(work / "probe-1.0.0.zip"), "rules": rules})
    admin.finish()
    admin.call("POST", "probe/notes", "Bleibt da".encode())
    page = admin.page()

    # Damit löscht die Migration alle Notizen und hält dann an. Zurück kommen sie nur aus der Sicherung.
    slow = f"{MODULES}/probe/data/langsam"
    toolbox.shell(f"touch {slow}")
    admin.call("POST", "modules/probe/update", {"content": admin.upload(work / "probe-1.1.0.zip")})
    job = admin.job(lambda job: job["step"] == "migrating")
    expect(job["step"] == "migrating" and not job["done"], f"Der Auftrag war zu schnell: {job}")
    damaged = f"{MODULES}/probe/data/beschaedigt"
    for _ in range(100):
        if "ja" in toolbox.shell(f"test -e {damaged} && echo ja; true"):
            break
        time.sleep(0.05)
    else:
        raise AssertionError("Die Migration kam nicht bis zur Pause.")
    docker("kill", "-s", "KILL", toolbox.name)
    docker("start", toolbox.name)
    toolbox.ready()
    expect(toolbox.health == "Healthy", f"Nach dem Abbruch {toolbox.health}\n{toolbox.logs()}")
    expect((admin.version(), admin.notes()) == ("1.0.0", ["Bleibt da"]),
           f"Nach dem Abbruch: {admin.version()} {admin.notes()}\n{toolbox.logs()}")

    toolbox.shell(f"rm {slow}")
    admin.call("POST", "modules/probe/update", {"content": admin.upload(work / "probe-1.1.0.zip")})
    admin.finish()
    expect((admin.version(), admin.notes()) == ("1.1.0", ["Bleibt da"]), f"Danach: {admin.version()} {admin.notes()}")
    expect("probe" in toolbox.shell("ls -A /data/backups").split(), "Vor dem Update wurde nicht gesichert.")
    expect(admin.page() != page, "Nach dem Update gilt dieselbe Adresse der Webseite.")
    try:
        urllib.request.urlopen(toolbox.url + page, timeout=60).close()
        raise AssertionError("Das Ticket der alten Version gilt noch.")
    except urllib.error.HTTPError as error:
        expect(error.code == 404, f"Altes Ticket: {error.code}")
    admin.call("POST", "modules/probe/remove", {"deleteData": True})
    admin.finish()
    left = toolbox.shell(f"ls -A {MODULES}/probe; ls -A /data/backups | grep probe; true").split()
    # Der Vermerk "entfernt" bleibt, sonst käme ein Modul aus dem Image beim nächsten Start wieder.
    expect(left == ["state.json"], f"Nach dem Entfernen liegt noch da: {left}")
    return ("die Webseite des Moduls kommt an, ein Update übersteht SIGKILL während der Migration, "
            "und nach dem Entfernen bleibt nichts übrig")


def snippets_come_with_the_image(work, login, landlock):
    """Auf einem neuen Server hat jeder Nutzer sofort Snippets, ohne dass ein Admin etwas tut."""
    options = login.options() + ([] if landlock else WITHOUT_LANDLOCK)
    toolbox = Toolbox("neu" if landlock else "neu-ohne-landlock", work / "leer", options)
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    user = Browser(toolbox, login, "bert", admin=False)
    created = user.call("POST", "snippets", "Bleibt da".encode(), "text/plain")
    docker("restart", toolbox.name)
    toolbox.ready()
    user = Browser(toolbox, login, "bert", admin=False)
    found = [snippet["id"] for snippet in user.call("GET", "snippets")["items"]]
    expect(found == [created["id"]], f"Nach dem Neustart: {found}\n{toolbox.logs()}")

    overview = Browser(toolbox, login).call("GET", "modules/admin")
    module = next(module for module in overview["modules"] if module["id"] == "snippets")
    expect(module["package"]["source"] == "image" and module["rules"]["enabled"] and module["rules"]["everyone"]
           and not overview["leftovers"], f"In der Verwaltung: {module}")
    processes = toolbox.shell("for p in /proc/[0-9]*; do tr '\\0' ' ' 2>/dev/null < $p/cmdline; echo; done; true").splitlines()
    starter = [line for line in processes if "module-starter" in line and "/modules/snippets/" in line]
    expect(len(starter) == 1, f"Der Starter von Snippets: {processes}")
    expect(("--unprotected" in starter[0]) != landlock, f"Der Schutz passt nicht: {starter}")
    expect(landlock or "only isolates modules in part" in toolbox.logs(), "Die Warnung fehlt.")
    return f"Snippets kommt mit dem Image und übersteht einen Neustart, {'mit' if landlock else 'mit Warnung auch ohne'} Landlock"


def write_zip(package, version, data_version):
    file = package.parent / f"probe-{version}.zip"
    manifest = json.loads((package / "module.json").read_text())
    manifest.update(version=version, dataVersion=data_version)
    # Das Aufräumen beim Start legt selbst eine Notiz an.
    manifest.pop("cleanupHours")
    with zipfile.ZipFile(file, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("module.json", json.dumps(manifest))
        for path in package.rglob("*"):
            name = path.relative_to(package)
            # Bibliotheken für andere Systeme machen das Paket nur groß.
            other = name.parts[0] == "runtimes" and len(name.parts) > 1 and not name.parts[1].startswith("linux")
            if path.is_file() and str(name) != "module.json" and not other:
                archive.write(path, name.as_posix())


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
    write_zip(package, "1.0.0", 1)
    write_zip(package, "1.1.0", 2)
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
            login = anmeldung.Login(work)
            with concurrent.futures.ThreadPoolExecutor() as pool:
                runs = [pool.submit(protected, work / "upload"), pool.submit(uploads_stay_off, work / "upload"),
                        pool.submit(image_packages_run, work / "image"),
                        pool.submit(update_survives_power_cut, work, login),
                        pool.submit(snippets_come_with_the_image, work, login, True),
                        pool.submit(snippets_come_with_the_image, work, login, False)]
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
