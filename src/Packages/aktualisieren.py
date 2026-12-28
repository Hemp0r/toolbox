#!/usr/bin/env python3
"""Schreibt in module.sha256 die neueste Version jedes Moduls, das dort steht. Quelle ist der Katalog von toolbox-module.

Aufruf: python3 src/Packages/aktualisieren.py
"""
import json
import pathlib
import urllib.request

CATALOG = "https://github.com/Hemp0r/toolbox-module/raw/katalog/toolbox.json"
LIST = pathlib.Path(__file__).resolve().parent / "module.sha256"

with urllib.request.urlopen(CATALOG, timeout=30) as answer:
    modules = {module["id"]: module["versions"] for module in json.load(answer)["modules"]}
lines = []
for line in LIST.read_text().splitlines():
    old = line.split()[1]
    id = old.rsplit("-", 1)[0]
    newest = max(modules[id], key=lambda version: [int(part) for part in version["version"].split(".")])
    new = f"{id}-{newest['version']}.zip"
    lines.append(f"{newest['sha256']}  {new}\n")
    print(new if new == old else f"{old} → {new}")
LIST.write_text("".join(lines))
