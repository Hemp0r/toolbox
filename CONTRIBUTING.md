# Contributing

Bug reports, ideas and pull requests are welcome, in English or German.

## Where things live

| You want to change | Repository |
|---|---|
| Core, website, desktop app, module SDK, image | this one |
| One of the included tools | [toolbox-module](https://github.com/Hemp0r/toolbox-module) |

To add a tool of your own, start with [writing a module](https://github.com/Hemp0r/toolbox-module/blob/main/docs/modul-schreiben.md)
(German).

## Before a pull request

For anything larger than a fix, please open an issue first, so we can agree on the direction.

You need the .NET SDK named in [`global.json`](global.json), on Linux also `libfontconfig1` for the desktop app tests.

```bash
dotnet build
```

```bash
dotnet test
```

Some tests drive real browsers. Install them once after the build:

```bash
pwsh tests/Toolbox.Browser.Tests/bin/Debug/net11.0/playwright.ps1 install chromium webkit
```

- Add or update tests for what you change.
- Texts that users see are written in English in the code, with the German translation in `de.json` or `texte.js`.
- Never put secrets, real addresses or personal data into code, tests or examples. Use `example.com`.

Security problems do not belong in issues or pull requests, see the [security policy](SECURITY.md).

By contributing you agree that your work is published under the [MIT license](LICENSE).
