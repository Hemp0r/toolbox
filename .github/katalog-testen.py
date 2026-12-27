#!/usr/bin/env python3
"""Spielt im echten Image ein Update aus dem Katalog ein: Snippets kommt mit dem Image, die nächste Version aus einem Katalog,
den dieses Skript bereitstellt. Danach ein Neustart ohne den Katalog.

Aufruf: python3 .github/katalog-testen.py <toolbox-image>
Braucht Docker und das .NET-SDK. Gelöscht wird nur, was das Skript selbst angelegt hat.
"""
import http.server
import importlib
import json
import pathlib
import ssl
import sys
import tempfile
import threading
import time
import zipfile

import anmeldung
import katalog

# Liest das Image ebenfalls aus dem ersten Argument.
tests = importlib.import_module("module-testen")
expect = tests.expect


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
    """Das Paket genau so, wie es in den Katalog käme, nur mit der nächsten Version."""
    built = folder / "gebaut"
    katalog.publish(katalog.ROOT / "src" / "Packages" / "Toolbox.Snippets", built)
    source = next(built.glob("snippets-*.zip"))
    with zipfile.ZipFile(source) as old:
        manifest = json.loads(old.read("module.json"))
        major, minor, _ = katalog.number(manifest["version"])
        manifest["version"] = f"{major}.{minor + 1}.0"
        target = folder / f"snippets-{manifest['version']}.zip"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as new:
            for name in old.namelist():
                if not name.endswith("/"):
                    new.writestr(name, json.dumps(manifest) if name == "module.json" else old.read(name))
    return target


def write_list(package, address):
    module, entry = katalog.read(package)
    entry["url"] = f"{address}/{package.name}"
    listing = {"format": 1, "name": "Toolbox", "modules": []}
    katalog.add(listing, module, entry)
    (package.parent / "toolbox.json").write_text(json.dumps(listing))
    return entry["version"]


def snippets(browser):
    overview = browser.call("GET", "modules/admin")
    package = next(module for module in overview["modules"] if module["id"] == "snippets")["package"]
    return package["version"], package["source"]


def update_from_catalog(work, package, login):
    catalog = Catalog(package.parent, login)
    version = write_list(package, catalog.address)
    (work / "leer").mkdir()
    (work / "leer" / "test").touch()
    toolbox = tests.Toolbox("katalog", work / "leer", [*login.options(), "-e", f"Modules__Catalog={catalog.address}/toolbox.json"])
    expect(toolbox.health == "Healthy", f"Zustand {toolbox.health}\n{toolbox.logs()}")
    admin = tests.Browser(toolbox, login)
    created = admin.call("POST", "snippets", "Bleibt da".encode(), "text/plain")
    before = snippets(admin)
    expect(before[1] == "image", f"Vorher: {before}")

    admin.call("POST", "modules/catalog/refresh")
    expect(admin.call("GET", "me")["updates"] == 1, f"Kein Update gemeldet: {admin.call('GET', 'modules/admin')['catalog']}")
    admin.call("POST", "modules/catalog/load", {"id": "snippets", "version": version})
    for _ in range(600):
        load = admin.call("GET", "modules/admin")["catalog"]["load"]
        if load["error"] or load["package"]:
            break
        time.sleep(0.1)
    expect(load["package"], f"Das Paket kommt nicht an: {load}\n{toolbox.logs()}")
    admin.call("POST", "modules/snippets/update", {"content": load["package"]["content"]})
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
    view = admin.call("GET", "modules/admin")["catalog"]
    expect(view["error"] and view["fetchedAt"], f"Ohne Katalog steht da: {view}")
    return f"Snippets {before[0]} wird aus dem Katalog zu {version}, mit allen Daten, und läuft ohne Katalog weiter"


def main():
    try:
        with tempfile.TemporaryDirectory(prefix="toolbox-katalog-") as folder:
            work = pathlib.Path(folder)
            (work / "liste").mkdir()
            package = pack(work / "liste")
            print("Läuft:", update_from_catalog(work, package, anmeldung.Login(work)))
    except (AssertionError, RuntimeError) as error:
        print("Fehler:", error, file=sys.stderr)
        return 1
    finally:
        tests.clean_up()
    return 0


if __name__ == "__main__":
    sys.exit(main())
