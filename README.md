# Toolbox

A self-hosted home for the small tools you use every day. One container, one login, your own data.

## Why

Moving a bit of text between two computers or turning a HEIC photo into a JPEG often ends on some random website that
gets to see your text and your photos. Toolbox puts these tools on your own server instead: no third-party web
service, no ads, no extra account per tool.

New tools are added as modules, so the toolbox can grow without touching its core. [How it works](#architecture) explains the idea.

## Features

**Tools**

- **Snippets:** send text from one device and pick it up on another. Snippets expire after 7 days unless you pin them.
- **Image converter:** convert up to 50 images in one go and download them one by one or as a ZIP.
  Reads HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF and BMP, writes JPEG, PNG and WebP. Metadata such as the GPS location
  can be removed. Images are not stored.
- **PDF tools:** merge, split, rotate and compress PDFs. Files are not stored.
- **Document metadata:** show and remove author, company, dates and custom fields in PDF and DOCX files. Files are not stored.
- **File drop:** upload files of up to 1 GB on one device and download them on another. Files are deleted after 7 days.
  Uploads are split into parts, so they pass through Cloudflare and nginx.

**Ways to use them**

- **Website** for desktop and phone.
- **Desktop app** for macOS, Windows and Linux: send the clipboard or fetch the latest snippet, with global shortcuts on
  macOS and Windows. The Windows version is built but not tested yet.
- **HTTP API** with personal access tokens. API docs are at `/docs`.
- **MCP server** for local AI agents such as Claude Code. It has its own port, an IP allowlist and read-only or
  read-write tokens.

**For more than one person**

- **Admins** choose on the website who may use which module, for single users or whole groups, and can switch modules off.
- New modules and updates come from a catalog. Nothing is installed until an admin agrees.
- If the operator allows it, admins can also add **Git repositories** with modules from other people.

**Under the hood**

- Sign-in through [Authelia](https://www.authelia.com) (OpenID Connect), so there are no passwords in Toolbox.
- Data is stored in SQLite, one database for the core and one per module process, with backups next to them. Dropped files are kept in a folder beside it.
- Runs in Docker with a read-only file system and without extra privileges.

## Getting started

You need Docker on `linux/amd64`.

### Starter kit

If you have neither Authelia nor a reverse proxy yet, the starter kit brings both. You need a public domain, with
`toolbox.<domain>` and `auth.<domain>` pointing to your server, and ports 80 and 443 open. In an empty folder:

```bash
curl -fLO https://raw.githubusercontent.com/Hemp0r/toolbox/main/startpaket/compose.yml
docker compose run --rm einrichten   # asks for domain, user name and password
docker compose up -d
```

Then open `https://toolbox.<domain>`. Details are in the [starter kit guide](docs/startpaket.md).

### With your own Authelia and reverse proxy

1. Copy [`compose.example.yml`](compose.example.yml) to `compose.yml` and replace everything in `<...>`.
2. Follow the [setup guide](docs/authelia.md) for Authelia, the data folder and the reverse proxy.
3. Run `docker compose up -d` and open your address in the browser.

The image is `ghcr.io/hemp0r/toolbox:latest`.

## Architecture

Toolbox is **one server with a small core and many modules**. The core knows who you are and what you may do. The modules
do the actual work. The website, the desktop app, scripts and AI agents are different doors to the same server.

```mermaid
flowchart LR
    browser["Browser<br/>desktop and phone"]
    app["Desktop app<br/>tray, shortcuts"]
    scripts["Scripts<br/>API token"]
    agents["AI agents<br/>agent token"]
    login["Authelia<br/>sign-in"]

    subgraph server["Your server: one container"]
        core["Core<br/>sessions, tokens, access,<br/>module management, backups"]
        snippets["Snippets<br/>own process"]
        more["Modules you install<br/>own process each"]
        inside["Images, documents, files<br/>still inside the core"]
        data[("/data<br/>SQLite and files")]
    end

    browser -->|website and API| core
    app -->|API| core
    scripts -->|API| core
    agents -->|MCP, own port| core
    core <-->|OpenID Connect| login
    core -->|private socket| snippets
    core -->|private socket| more
    core --- inside
    core --- data
```

### What makes it a toolbox

- **The core stays small.** It takes on only what a module cannot do for itself, or must not decide for itself: sign-in,
  access, isolation, updates, backups.
- **A module is a complete tool.** It brings its own page, its own API under `/api/<id>` and its own tools for AI agents.
  Leave one out and nothing else breaks.
- **Modules do not know each other.** They call neither each other nor the core. The core calls them.
- **Your data stays with you.** Sign-in runs through your own Authelia. The server contacts the module catalog on GitHub once a day,
  and you can switch that off. A module package that needs the network has to say so, and an admin has to agree.

### The parts

| Part | What it does | Code |
|---|---|---|
| **Core** | Checks every request before a module sees it, starts and stops modules, serves the website, the API and MCP | `src/Toolbox.Host` |
| **Website** | Navigation, administration and a frame around each module page | `src/Toolbox.Web` |
| **Desktop app** | Sits in the tray and exchanges snippets with your server | `src/Toolbox.Desktop` |
| **Module packages** | One folder per module that runs in its own process | `src/Packages` |
| **Modules in the core** | Images, documents and files, which have not moved out yet | `src/Modules` |
| **Module SDK** | Everything a C# module needs to talk to the core | `src/Toolbox.Module`, `src/Toolbox.Abstractions` |
| **UI kit** | Shared look and controls, copied into each package at build time | `src/Toolbox.Kit` |
| **Starter** | Locks a module in before it starts | `src/Toolbox.Starter` |

### What happens when you use a module

1. The core checks your session or token, and whether you may use this module.
2. If the module is asleep, the core starts it. After 10 minutes without a request it ends again and frees its memory.
3. The core passes the request on and tells the module who is asking. Your cookie and token never reach it.
4. The module answers from its own database, and the core lets only harmless headers through.

A module's page runs in a sandboxed frame. It cannot read your session and reaches only its own module, through a small
JavaScript SDK. Where the Linux kernel supports Landlock, the module's process is locked in too and cannot open the files
of the core or of other modules. The administration page shows what your server can enforce. Images, documents and
files still run inside the core and therefore have its full rights.

What the core promises to modules, and what it expects from them, is the [module contract](docs/modul-vertrag.md). It has a
version number, so a module knows whether it fits.

### Web and desktop

| | Website | Desktop app |
|---|---|---|
| Runs on | any current browser, also on a phone | macOS, Windows, Linux |
| Can do | everything | send the clipboard, fetch and copy snippets |
| Signs in | through Authelia | once through the browser, then with a token kept in the system's key store |
| Needs a server | yes | yes |

The app is a companion to the website, not a replacement: it opens the website for everything else.

### Where it is heading

None of this exists yet.

- **Contract 1.0:** Images, documents, files and the generators become packages like Snippets, so no tool of ours runs inside the core
  any more. Module pages are written in JavaScript, their functions in C#.
  ([design](docs/superpowers/specs/2026-12-27-modul-vertrag-1-design.md), in German)
- **Public links:** modules will be able to offer single addresses without sign-in, for short links or one-time secrets.
- **Local mode:** the desktop app starts its own Toolbox on your computer, without a server. It is an environment of its own with its own
  data and does not sync. On Windows and macOS, modules are not isolated there, and the app will say so. Modules state which systems they support,
  and those that only make sense on a server are not offered.

## Documentation

The website and the app are available in English and German. The guides are currently in German.

| Guide | Content |
|---|---|
| [Starter kit](docs/startpaket.md) | Toolbox, Authelia and Caddy on a new server |
| [Setup](docs/authelia.md) | Authelia, reverse proxy, Unraid |
| [Website and desktop app](docs/oberflaeche.md) | using both, building the app |
| [AI agents](docs/mcp.md) | enabling MCP and connecting an agent |
| [Writing a module](docs/modul-schreiben.md) | adding your own tool |
| [Module contract](docs/modul-vertrag.md) | how modules run in their own process, for any language on .NET |

## Development

Toolbox is written in C# on .NET 11, with Blazor WebAssembly for the website and Avalonia for the desktop app.

```bash
dotnet build
dotnet test   # needs qpdf, on macOS: brew install qpdf
```

## Planned

- English versions of the guides

## License

[MIT](LICENSE). Image conversion uses [Magick.NET](https://github.com/dlemstra/Magick.NET), which comes with its own
licenses. PDF tools use [qpdf](https://qpdf.org) (Apache License 2.0), installed in the image from Ubuntu.
