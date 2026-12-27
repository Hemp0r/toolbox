#!/usr/bin/env python3
"""Legt neue Versionen der Module aus src/Packages in den Katalog: als Release und als Eintrag in toolbox.json auf dem
Branch "katalog". Von dort holt jede Toolbox die Liste.

Aufruf: python3 .github/katalog.py bauen <ordner>            baut, was noch nicht im Katalog steht
        python3 .github/katalog.py veröffentlichen <ordner>  veröffentlicht, was "bauen" dorthin gelegt hat

Stirbt ein Lauf mittendrin, macht der nächste dort weiter. Eine Version, die schon im Release liegt, wird nie ersetzt.
"""
import hashlib
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
BRANCH = "katalog"
KEEP = 20
README = """# Katalog der Toolbox

Diesen Branch schreibt das CI, siehe `.github/katalog.py` auf `main`. In `toolbox.json` stehen die Module, die jede Toolbox
ihren Admins anbietet. Die Pakete selbst liegen bei den Releases.
"""
AUTHOR = ("github-actions[bot]", "41898282+github-actions[bot]@users.noreply.github.com")


def after(step):
    """Für die Prüfung: läuft nach jedem Schritt, nach dem der Lauf sterben könnte."""


def run(*command, input=None, fail=True):
    result = subprocess.run(command, cwd=ROOT, input=input, capture_output=True, text=True)
    if fail and result.returncode != 0:
        sys.exit(f"{' '.join(command[:3])}: {result.stderr.strip() or result.stdout.strip()}")
    return result if not fail else result.stdout


def number(version):
    return tuple(int(part) for part in version.split("."))


def fetch():
    """Der Commit und die Liste, die gerade gelten. (None, leere Liste), wenn es den Branch noch nicht gibt."""
    # Mit "--exit-code" heißt 2: gibt es nicht. Alles andere ist ein Fehler, und mit leerer Liste gingen alle Einträge verloren.
    found = run("git", "ls-remote", "--exit-code", "--heads", "origin", f"refs/heads/{BRANCH}", fail=False)
    if found.returncode == 2:
        return None, {"format": 1, "name": "Toolbox", "modules": []}
    if found.returncode != 0:
        sys.exit(f"Der Branch „{BRANCH}“ ist nicht lesbar: {found.stderr.strip()}")
    commit = found.stdout.split()[0]
    run("git", "fetch", "--quiet", "--depth=1", "origin", commit)
    return commit, json.loads(run("git", "show", f"{commit}:toolbox.json"))


def publish(project, folder):
    pathlib.Path(folder).mkdir(parents=True, exist_ok=True)
    """Ohne Architektur: Das Paket läuft auf allen, die es im Image gibt."""
    with tempfile.TemporaryDirectory() as temporary:
        run("dotnet", "publish", str(project), "-c", "Release", "-o", temporary, f"-p:ModulePackageDir={folder}")


def build(folder):
    folder = pathlib.Path(folder).resolve()
    folder.mkdir(parents=True, exist_ok=True)
    _, listing = fetch()
    known = {module["id"]: [version["version"] for version in module["versions"]] for module in listing["modules"]}
    for file in sorted(ROOT.glob("src/Packages/*/module.json")):
        manifest = json.loads(file.read_text(encoding="utf-8"))
        id, version = manifest["id"], manifest["version"]
        newest = max(known.get(id, []), key=number, default=None)
        if newest is not None and number(version) < number(newest):
            sys.exit(f"„{id}“ hat Version {version}, im Katalog steht schon {newest}. Eine neue muss höher sein.")
        if version == newest:
            print(f"{id} {version} steht im Katalog")
            continue
        publish(file.parent, folder)
        print(f"{id} {version} gebaut")


def read(package):
    """Der Eintrag für genau dieses Paket, mit der ID und den Texten des Moduls."""
    content = package.read_bytes()
    with zipfile.ZipFile(package) as archive:
        manifest = json.loads(archive.read("module.json"))
    id, version = manifest["id"], manifest["version"]
    if package.name != f"{id}-{version}.zip":
        sys.exit(f"In {package.name} steckt „{id}“ {version}.")
    entry = {"version": version, "contract": manifest["contract"]}
    if "arch" in manifest:
        entry["arch"] = manifest["arch"]
    entry |= {
        "url": f"https://github.com/{repository()}/releases/download/modul-{id}-{version}/{package.name}",
        "sha256": hashlib.sha256(content).hexdigest(),
        "size": len(content),
    }
    module = {"id": id, "name": manifest["name"], "description": manifest["description"]}
    # Ohne die Rollen: Die zeigt erst das geladene Paket.
    translations = {language: texts for language, all in manifest.get("translations", {}).items()
                    if (texts := {field: all[field] for field in ("name", "description") if field in all})}
    if translations:
        module["translations"] = translations
    return module, entry


def repository():
    return os.environ.get("GITHUB_REPOSITORY") or re.search(
        r"github\.com[:/](.+?)(?:\.git)?$", run("git", "remote", "get-url", "origin").strip())[1]


def add(listing, module, entry):
    """Nimmt die Version auf. Name und Beschreibung kommen von der neuesten."""
    versions = next((m["versions"] for m in listing["modules"] if m["id"] == module["id"]), [])
    versions = sorted([entry, *versions], key=lambda version: number(version["version"]), reverse=True)[:KEEP]
    others = [m for m in listing["modules"] if m["id"] != module["id"]]
    listing["modules"] = sorted([*others, module | {"versions": versions}], key=lambda m: m["id"])


def ensure_release(package, title, tag):
    """Danach gibt es das Release mit einem Paket darin, vielleicht aus einem früheren Lauf."""
    found = run("gh", "release", "view", tag, "--json", "isDraft,assets", fail=False)
    if found.returncode != 0 and "release not found" not in found.stderr:
        sys.exit(f"gh release view {tag}: {found.stderr.strip()}")
    release = json.loads(found.stdout) if found.returncode == 0 else None
    # Den sah noch niemand: "gh" legt zuerst einen Entwurf an und starb davor, ihn zu veröffentlichen.
    if release is not None and release["isDraft"]:
        run("gh", "release", "delete", tag, "--yes")
        release = None
    if release is None:
        run("gh", "release", "create", tag, str(package), "--latest=false",
            "--target", run("git", "rev-parse", "HEAD").strip(), "--title", title,
            "--notes", "Ein Modul für die Toolbox. Installiert wird es auf ihrer Seite „Module“.")
    elif package.name not in [asset["name"] for asset in release["assets"]]:
        run("gh", "release", "upload", tag, str(package))


def release(folder):
    for package in sorted(pathlib.Path(folder).resolve().glob("*.zip")):
        module, entry = read(package)
        tag = f"modul-{module['id']}-{entry['version']}"
        ensure_release(package, f"{module['name']} {entry['version']}", tag)
        after("release")
        # Was wirklich dort liegt, denn ein früherer Lauf hat vielleicht andere Bytes gebaut.
        with tempfile.TemporaryDirectory() as temporary:
            run("gh", "release", "download", tag, "-p", package.name, "-D", temporary)
            module, entry = read(pathlib.Path(temporary) / package.name)
        commit, listing = fetch()
        add(listing, module, entry)
        push(commit, listing, f"{module['name']} {entry['version']}")
        print(f"{module['id']} {entry['version']} veröffentlicht")


def push(parent, listing, message):
    """Ohne den Arbeitsordner anzufassen. Kam jemand dazwischen, lehnt Git ab, und der nächste Lauf versucht es wieder."""
    files = {"README.md": README, "toolbox.json": json.dumps(listing, ensure_ascii=False, indent=2) + "\n"}
    blobs = {name: run("git", "hash-object", "-w", "--stdin", input=text).strip() for name, text in files.items()}
    tree = run("git", "mktree", input="".join(f"100644 blob {blob}\t{name}\n" for name, blob in blobs.items())).strip()
    commit = run("git", "-c", f"user.name={AUTHOR[0]}", "-c", f"user.email={AUTHOR[1]}", "commit-tree", tree,
                 *(["-p", parent] if parent else []), "-m", message).strip()
    run("git", "-c", "credential.helper=", "-c", "credential.helper=!gh auth git-credential",
        "push", "--quiet", "origin", f"{commit}:refs/heads/{BRANCH}")


if __name__ == "__main__":
    commands = {"bauen": build, "veröffentlichen": release}
    if len(sys.argv) != 3 or sys.argv[1] not in commands:
        sys.exit(__doc__)
    commands[sys.argv[1]](sys.argv[2])
