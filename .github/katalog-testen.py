#!/usr/bin/env python3
"""Spielt im echten Image ein Update aus dem Katalog ein: Snippets kommt mit dem Image, die nächste Version aus einem Katalog,
den dieses Skript bereitstellt. Danach ein Neustart ohne den Katalog. Gleichzeitig dasselbe mit einem Testmodul aus einem
fremden Repository, das ein Admin einträgt.

Aufruf: python3 .github/katalog-testen.py <toolbox-image>
Braucht Docker und das .NET-SDK. Gelöscht wird nur, was das Skript selbst angelegt hat.
"""
import concurrent.futures
import hashlib
import http.server
import importlib
import json
import pathlib
import ssl
import subprocess
import sys
import tempfile
import threading
import time
import zipfile

import anmeldung

# Liest das Image ebenfalls aus dem ersten Argument.
tests = importlib.import_module("module-testen")
expect = tests.expect
ROOT = pathlib.Path(__file__).resolve().parent.parent


class Catalog:
    """Ein Katalog über https, mit dem Zertifikat des Anmeldedienstes."""

    def __init__(self, folder, login):
        class Handler(http.server.SimpleHTTPRequestHandler):
            def __init__(self, *arguments):
                super().__init__(*arguments, directory=str(folder))

            def log_message(self, *_):
                pass

        self.server = http.server.ThreadingHTTPServer(("0.0.0.0", 0), Handler)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(login.certificate, login.key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        self.address = f"https://{anmeldung.HOST}:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def stop(self):
        self.server.shutdown()
        self.server.server_close()


def pack(folder):
    """Dasselbe Paket wie im Image, nur mit der nächsten Version."""
    loaded = folder / "geladen"
    subprocess.run(["bash", str(ROOT / "src" / "Packages" / "laden.sh"), str(loaded)], check=True)
    source = next(loaded.glob("snippets-*.zip"))
    with zipfile.ZipFile(source) as old:
        manifest = json.loads(old.read("module.json"))
        major, minor, _ = map(int, manifest["version"].split("."))
        manifest["version"] = f"{major}.{minor + 1}.0"
        target = folder / f"snippets-{manifest['version']}.zip"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as new:
            for name in old.namelist():
                if not name.endswith("/"):
                    new.writestr(name, json.dumps(manifest) if name == "module.json" else old.read(name))
    return target


def write_list(address, folder, *packages):
    """Die Versionen eines Moduls von der ältesten zur neuesten, wie sie im Katalog stehen."""
    modules = {}
    for package in packages:
        with zipfile.ZipFile(package) as archive:
            manifest = json.loads(archive.read("module.json"))
        content = package.read_bytes()
        module = modules.setdefault(manifest["id"], {"versions": []})
        module |= {name: manifest[name] for name in ("id", "name", "description")}
        module["versions"].insert(0, {
            "version": manifest["version"], "contract": manifest["contract"], "url": f"{address}/{package.name}",
            "sha256": hashlib.sha256(content).hexdigest(), "size": len(content)})
    (folder / "toolbox.json").write_text(json.dumps({"format": 1, "name": "Toolbox", "modules": list(modules.values())}))
    return manifest["version"]


def installed(browser, module):
    overview = browser.call("GET", "modules/admin")
    return next(found for found in overview["modules"] if found["id"] == module)["package"]


def snippets(browser):
    package = installed(browser, "snippets")
    return package["version"], package["source"]


def load(browser, module, version, address=None):
    """Lädt das Paket auf den Server und gibt zurück, was der Admin bestätigt."""
    browser.call("POST", "modules/catalog/load", {"id": module, "version": version, "address": address})
    for _ in range(600):
        found = browser.call("GET", "modules/admin")["catalog"]["load"]
        if found["error"] or found["package"]:
            break
        time.sleep(0.1)
    expect(found["package"], f"Das Paket kommt nicht an: {found}\n{browser.toolbox.logs()}")
    return {name: found["package"][name] for name in ("content", "address", "takesOver")}


def refused(code, action):
    try:
        action()
    except AssertionError as error:
        expect(f": {code} " in str(error), f"Statt {code}: {error}")
        return str(error)
    raise AssertionError(f"Das hätte mit {code} scheitern müssen.")


def update_from_catalog(work, package, login):
    catalog = Catalog(package.parent, login)
    version = write_list(catalog.address, package.parent, package)
    toolbox = tests.Toolbox("katalog", work / "leer", [*login.options(), "-e", f"Modules__Catalog={catalog.address}/toolbox.json"])
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    admin = tests.Browser(toolbox, login)
    created = admin.call("POST", "snippets", "Bleibt da".encode(), "text/plain")
    before = snippets(admin)
    expect(before[1] == "image", f"Vorher: {before}")

    admin.call("POST", "modules/catalog/refresh")
    expect(admin.call("GET", "me")["updates"] == 1, f"Kein Update gemeldet: {admin.call('GET', 'modules/admin')['catalog']}")
    refused(403, lambda: admin.call("POST", "modules/catalog/sources", {"address": f"{catalog.address}/berta/test"}))
    admin.call("POST", "modules/snippets/update", load(admin, "snippets", version))
    admin.finish()

    def unchanged(when):
        expect(snippets(admin) == (version, "catalog"), f"{when}: {snippets(admin)}\n{toolbox.logs()}")
        found = [snippet["id"] for snippet in admin.call("GET", "snippets")["items"]]
        expect(found == [created["id"]], f"{when}, Snippets: {found}\n{toolbox.logs()}")
        expect(admin.call("GET", "me")["updates"] == 0, f"{when}: Das Update wird noch gemeldet.")

    unchanged("Nach dem Update")
    catalog.stop()
    tests.docker("restart", toolbox.name)
    toolbox.ready()
    expect(toolbox.health == "Healthy", f"Ohne Katalog {toolbox.health}\n{toolbox.logs()}")
    admin = tests.Browser(toolbox, login)
    unchanged("Ohne Katalog")
    admin.call("POST", "modules/catalog/refresh")
    view = admin.call("GET", "modules/admin")["catalog"]["sources"][0]
    expect(view["error"] and view["fetchedAt"], f"Ohne Katalog steht da: {view}")
    return f"Snippets {before[0]} wird aus dem Katalog zu {version}, mit allen Daten, und läuft ohne Katalog weiter"


def update_from_repository(work, package, login):
    """Ein Modul aus einem fremden Repository: eintragen, installieren, aktualisieren, Adresse entfernen, Neustart."""
    folder = work / "fremd"
    tests.write_zip(package, "1.0.0", 1)
    tests.write_zip(package, "1.1.0", 2)
    first, second = (package.parent / f"probe-{version}.zip" for version in ("1.0.0", "1.1.0"))
    repository = folder / "berta" / "test" / "raw" / "HEAD"
    repository.mkdir(parents=True)
    for file in (first, second):
        (folder / file.name).write_bytes(file.read_bytes())
    server = Catalog(folder, login)
    address = f"{server.address}/berta/test"
    # Snippets gehört der Toolbox, auch wenn es hier eine höhere Version gibt.
    foreign = folder / "snippets-99.0.0.zip"
    with zipfile.ZipFile(first) as old, zipfile.ZipFile(foreign, "w", zipfile.ZIP_DEFLATED) as new:
        manifest = json.loads(old.read("module.json"))
        manifest.update(id="snippets", version="99.0.0")
        for name in old.namelist():
            new.writestr(name, json.dumps(manifest) if name == "module.json" else old.read(name))
    write_list(server.address, repository, first, foreign)

    toolbox = tests.Toolbox("fremd", work / "leer", [*login.options(), "-e", "Modules__AllowCommunity=true"])
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    admin = tests.Browser(toolbox, login)
    source = admin.call("POST", "modules/catalog/sources", {"address": address + ".git"})
    expect(source["address"] == address and len(source["offers"]) == 2, f"Eingetragen: {source}")
    offer = next(offer for offer in admin.call("GET", "modules/admin")["catalog"]["offers"] if offer["id"] == "snippets")
    expect(offer["version"] is None and offer["note"], f"Snippets aus fremder Quelle: {offer}")
    refused(409, lambda: admin.call("POST", "modules/catalog/load", {"id": "snippets", "version": "99.0.0", "address": address}))

    rules = {"enabled": True, "everyone": True, "users": [], "groups": []}
    admin.call("POST", "modules/probe/install", {**load(admin, "probe", "1.0.0", address), "rules": rules})
    admin.finish()
    admin.call("POST", "probe/notes", "Bleibt da".encode())
    write_list(server.address, repository, first, second)
    admin.call("POST", "modules/catalog/refresh")
    expect(admin.call("GET", "me")["updates"] == 1, f"Kein Update gemeldet: {admin.call('GET', 'modules/admin')['catalog']}")
    admin.call("POST", "modules/probe/update", load(admin, "probe", "1.1.0", address))
    admin.finish()

    admin.call("POST", "modules/catalog/sources/remove", {"address": address})
    server.stop()
    tests.docker("restart", toolbox.name)
    toolbox.ready()
    expect(toolbox.health == "Healthy", f"Ohne die Adresse {toolbox.health}\n{toolbox.logs()}")
    admin = tests.Browser(toolbox, login)
    package = installed(admin, "probe")
    expect((package["version"], package["source"], package["address"], package["hasUpdates"]) == ("1.1.0", "community", address, False),
           f"Nach dem Neustart: {package}")
    expect(admin.notes() == ["Bleibt da"], f"Notizen: {admin.notes()}\n{toolbox.logs()}")
    return "ein Modul aus einem fremden Repository wird aktualisiert, behält seine Daten und läuft ohne die Adresse weiter"


def main():
    failed = False
    try:
        with tempfile.TemporaryDirectory(prefix="toolbox-katalog-") as folder:
            work = pathlib.Path(folder)
            (work / "liste").mkdir()
            (work / "leer").mkdir()
            (work / "leer" / "test").touch()
            package = pack(work / "liste")
            subprocess.run(["dotnet", "publish", str(ROOT / "tests" / "Toolbox.TestPackage"), "-c", "Release",
                            "-o", str(work / "paket"), "-v", "quiet", "--nologo"], check=True)
            login = anmeldung.Login(work)
            with concurrent.futures.ThreadPoolExecutor() as pool:
                for run in [pool.submit(update_from_catalog, work, package, login),
                            pool.submit(update_from_repository, work, work / "paket", login)]:
                    try:
                        print("Läuft:", run.result())
                    except (AssertionError, RuntimeError) as error:
                        failed = True
                        print("Fehler:", error, file=sys.stderr)
    finally:
        tests.clean_up()
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
