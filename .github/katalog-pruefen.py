#!/usr/bin/env python3
"""Prüft katalog.py: gegen ein leeres Git-Repository, ein nachgestelltes "gh" und Pakete ohne Inhalt. Fragt nichts im Netz.

Aufruf: python3 .github/katalog-pruefen.py
"""
import hashlib
import json
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile
import zipfile

# Steht für "gh": Ein Release ist ein Ordner.
FAKE_GH = f"""#!{sys.executable}
import json, os, pathlib, shutil, sys
root, a = pathlib.Path(os.environ["RELEASES"]), sys.argv[1:]
(root / "aufrufe").open("a").write(" ".join(a) + "\\n")
assert a[0] == "release", a
folder = root / a[2]
if a[1] == "view":
    if (root / "kaputt").exists():
        sys.exit("HTTP 502")
    if not folder.exists():
        sys.exit("release not found")
    print(json.dumps({{"isDraft": (folder / ".entwurf").exists(),
                      "assets": [{{"name": f.name}} for f in folder.glob("*.zip")]}}))
elif a[1] == "create":
    assert not folder.exists() and "--latest=false" in a and "--target" in a, a
    folder.mkdir()
    shutil.copy(a[3], folder)
elif a[1] == "upload":
    shutil.copy(a[3], folder)
elif a[1] == "delete":
    assert (folder / ".entwurf").exists(), "Nur Entwürfe dürfen weg"
    shutil.rmtree(folder)
elif a[1] == "download":
    shutil.copy(folder / a[a.index("-p") + 1], a[a.index("-D") + 1])
else:
    sys.exit(f"unbekannt: {{a}}")
"""


class Stop(Exception):
    pass


class Test:
    def __init__(self, folder):
        self.folder = folder
        self.origin, self.repository, self.releases = folder / "origin.git", folder / "repo", folder / "releases"
        self.releases.mkdir()
        (folder / "bin").mkdir()
        gh = folder / "bin" / "gh"
        gh.write_text(FAKE_GH)
        gh.chmod(0o755)
        os.environ.update(
            PATH=f"{folder / 'bin'}{os.pathsep}{os.environ['PATH']}", RELEASES=str(self.releases),
            GITHUB_REPOSITORY="berta/toolbox", GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1")
        self.git("init", "-q", "--bare", "-b", "main", str(self.origin), at=folder)
        self.git("init", "-q", "-b", "main", str(self.repository), at=folder)
        self.git("remote", "add", "origin", str(self.origin))
        self.module("snippets", "1.0.0")
        shutil.copy(pathlib.Path(__file__).with_name("katalog.py"), self.repository)
        self.git("add", "-A")
        self.git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-qm", "x")
        self.git("push", "-q", "origin", "main")
        sys.path.insert(0, str(self.repository))
        import katalog
        self.katalog = katalog
        katalog.ROOT = self.repository
        katalog.publish = self.publish
        self.content = "erster Bau"

    def git(self, *arguments, at=None):
        return subprocess.run(["git", *arguments], cwd=at or self.repository, check=True, capture_output=True, text=True).stdout

    def module(self, id, version, name=None, **more):
        project = self.repository / "src" / "Packages" / f"Toolbox.{id.title()}"
        project.mkdir(parents=True, exist_ok=True)
        (project / "module.json").write_text(json.dumps(
            {"contract": "1.0", "id": id, "name": name or id.title(), "description": "Zum Testen", "version": version} | more))

    def publish(self, project, folder):
        manifest = json.loads((project / "module.json").read_text())
        with zipfile.ZipFile(folder / f"{manifest['id']}-{manifest['version']}.zip", "w") as package:
            package.writestr("module.json", json.dumps(manifest))
            package.writestr("inhalt", self.content)

    def run(self, stop=None):
        """Ein Lauf im CI, der nach dem Schritt "stop" stirbt."""
        def after(step):
            if step == stop:
                raise Stop
        self.katalog.after = after
        out = self.folder / "aus"
        shutil.rmtree(out, ignore_errors=True)
        try:
            self.katalog.build(out)
            self.katalog.release(out)
        except Stop:
            assert stop, "Hier sollte nichts sterben"
        else:
            assert not stop, f"{stop} kam nie vor"

    def listed(self):
        return json.loads(self.git("show", "katalog:toolbox.json", at=self.origin))

    def versions(self, id="snippets"):
        return [v["version"] for m in self.listed()["modules"] if m["id"] == id for v in m["versions"]]

    def commits(self):
        return int(self.git("rev-list", "--count", "katalog", at=self.origin))

    def check_entries(self):
        """Jeder Eintrag beschreibt genau das Paket, das im Release liegt."""
        for module in self.listed()["modules"]:
            for version in module["versions"]:
                name = f"{module['id']}-{version['version']}.zip"
                tag = f"modul-{module['id']}-{version['version']}"
                assert version["url"] == f"https://github.com/berta/toolbox/releases/download/{tag}/{name}", version
                content = (self.releases / tag / name).read_bytes()
                assert version["sha256"] == hashlib.sha256(content).hexdigest() and version["size"] == len(content), version


def expect_exit(text, action):
    try:
        action()
    except SystemExit as ex:
        assert text in str(ex), ex
    else:
        raise AssertionError(f"„{text}“ kam nicht")


def main():
    with tempfile.TemporaryDirectory() as folder:
        test = Test(pathlib.Path(folder))
        before = (test.git("status", "--porcelain"), test.git("rev-parse", "HEAD", "--abbrev-ref", "HEAD"))

        # Ein Pull Request baut nur.
        test.katalog.build(test.folder / "aus")
        assert (test.folder / "aus" / "snippets-1.0.0.zip").exists()
        assert not list(test.releases.iterdir()) and "katalog" not in test.git("branch", at=test.origin)

        # Der erste Lauf stirbt nach dem Release. Der nächste baut anders und nimmt trotzdem das veröffentlichte Paket.
        test.run(stop="release")
        assert "katalog" not in test.git("branch", at=test.origin)
        test.content = "zweiter Bau"
        test.run()
        assert test.versions() == ["1.0.0"]
        test.check_entries()
        with zipfile.ZipFile(test.releases / "modul-snippets-1.0.0" / "snippets-1.0.0.zip") as package:
            assert package.read("inhalt") == b"erster Bau"
        assert sorted(test.git("ls-tree", "--name-only", "katalog", at=test.origin).split()) == ["README.md", "toolbox.json"]
        assert test.listed()["format"] == 1

        # Nichts Neues: kein Release, kein Commit, nicht einmal ein Aufruf.
        calls = (test.releases / "aufrufe").read_text()
        test.run()
        assert test.commits() == 1 and calls == (test.releases / "aufrufe").read_text()
        print("Erster Lauf, Abbruch und Lauf ohne Neues: gut")

        # Höhere Version und ein zweites Modul in einem Lauf, der beim zweiten stirbt.
        test.module("snippets", "1.10.0", name="Schnipsel")
        test.module("ping", "0.1.0", contract="1.1", translations={
            "de": {"description": "Auf Deutsch", "roles": {}}, "fr": {"roles": {}}})
        test.run(stop="release")
        test.run()
        assert test.versions() == ["1.10.0", "1.0.0"] and test.versions("ping") == ["0.1.0"], test.listed()
        assert [m["name"] for m in test.listed()["modules"]] == ["Ping", "Schnipsel"]
        assert [m.get("translations") for m in test.listed()["modules"]] == [{"de": {"description": "Auf Deutsch"}}, None]
        test.check_entries()

        # Ein Entwurf ohne Paket, wie ihn ein abgebrochenes "gh release create" hinterlässt.
        test.module("snippets", "1.11.0")
        draft = test.releases / "modul-snippets-1.11.0"
        draft.mkdir()
        (draft / ".entwurf").touch()
        test.run()
        assert not (draft / ".entwurf").exists() and test.versions()[0] == "1.11.0"
        # Veröffentlicht, aber das Paket fehlt.
        test.module("snippets", "1.12.0")
        (test.releases / "modul-snippets-1.12.0").mkdir()
        test.run()
        assert test.versions()[0] == "1.12.0"
        test.check_entries()
        print("Neue Versionen und halbe Releases: gut")

        # Eine kleinere Version ist ein Versehen.
        test.module("snippets", "1.9.0")
        expect_exit("1.12.0", lambda: test.katalog.build(test.folder / "aus"))

        # GitHub antwortet nicht: Das heißt nicht, dass es das Release nicht gibt.
        test.module("snippets", "1.13.0")
        (test.releases / "kaputt").touch()
        expect_exit("502", test.run)
        (test.releases / "kaputt").unlink()
        # Ebenso der Branch: Mit einer leeren Liste gingen alle Einträge verloren.
        origin = test.git("remote", "get-url", "origin").strip()
        test.git("remote", "set-url", "origin", str(test.folder / "gibtsnicht"))
        expect_exit("katalog", lambda: test.katalog.build(test.folder / "aus"))
        test.git("remote", "set-url", "origin", origin)
        assert test.versions()[0] == "1.12.0"

        # Höchstens 20 Versionen.
        for minor in range(13, 33):
            test.module("snippets", f"1.{minor}.0")
            test.run()
        assert test.versions() == [f"1.{minor}.0" for minor in range(32, 12, -1)], test.versions()
        test.check_entries()
        print("Fehler und Grenzen: gut")

        test.module("snippets", "1.0.0")
        shutil.rmtree(test.repository / "src" / "Packages" / "Toolbox.Ping")
        after = (test.git("status", "--porcelain"), test.git("rev-parse", "HEAD", "--abbrev-ref", "HEAD"))
        assert before == after, "Das Skript hat am Arbeitsordner etwas geändert"
    print("Alles gut.")


main()
