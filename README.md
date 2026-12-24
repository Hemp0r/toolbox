# Toolbox

A self-hosted home for the small tools you use every day. One container, one login, your own data.

## Why

Moving a bit of text between two computers or turning a HEIC photo into a JPEG often ends on some random website that
gets to see your text and your photos. Toolbox puts these tools on your own server instead: no third-party web
service, no ads, no extra account per tool.

New tools are added as modules, so the toolbox can grow without touching its core.

## Features

**Tools**

- **Snippets:** send text from one device and pick it up on another. Snippets expire after 7 days unless you pin them.
- **Image converter:** convert up to 50 images in one go and download them one by one or as a ZIP.
  Reads HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF and BMP, writes JPEG, PNG and WebP. Metadata such as the GPS location
  can be removed. Images are not stored.

**Ways to use them**

- **Website** for desktop and phone.
- **Desktop app** for macOS, Windows and Linux: send the clipboard or fetch the latest snippet, with global shortcuts on
  macOS and Windows. The Windows version is built but not tested yet.
- **HTTP API** with personal access tokens. API docs are at `/docs`.
- **MCP server** for local AI agents such as Claude Code. It has its own port, an IP allowlist and read-only or
  read-write tokens.

**Under the hood**

- Sign-in through [Authelia](https://www.authelia.com) (OpenID Connect), so there are no passwords in Toolbox.
- Data is stored in a single SQLite database, with backups next to it.
- Runs in Docker with a read-only file system and without extra privileges.

## Getting started

You need Docker on `linux/amd64`, a reverse proxy with HTTPS, and Authelia.

1. Copy [`compose.example.yml`](compose.example.yml) to `compose.yml` and replace everything in `<...>`.
2. Follow the [setup guide](docs/authelia.md) for Authelia, the data folder and the reverse proxy.
3. Run `docker compose up -d` and open your address in the browser.

The image is `ghcr.io/hemp0r/toolbox:latest`.

## Documentation

The website, the app and the guides are currently in German.

| Guide | Content |
|---|---|
| [Setup](docs/authelia.md) | Authelia, reverse proxy, Unraid |
| [Website and desktop app](docs/oberflaeche.md) | using both, building the app |
| [AI agents](docs/mcp.md) | enabling MCP and connecting an agent |
| [Writing a module](docs/modul-schreiben.md) | adding your own tool |

## Development

Toolbox is written in C# on .NET 11, with Blazor WebAssembly for the website and Avalonia for the desktop app.

```bash
dotnet build
dotnet test
```

## Planned

- More languages for the website, the app and the guides

## License

[MIT](LICENSE). Image conversion uses [Magick.NET](https://github.com/dlemstra/Magick.NET), which comes with its own
licenses.
