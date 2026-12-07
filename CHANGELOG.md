# Changelog

All notable changes to this project are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/) and the project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- "Importar datos de mi base local" can now take many tables at once: quick choices «Casi todo» (everything except EF's migration history, pending outbox messages and session/reset tokens), «Todas», «Ninguna» and «Usuarios y clientes», a box per schema, and a counter. The confirmation lists only the tables that hold rows when there are many, with the total.

## [0.4.1] - 2026-12-07

### Added
- "Actualizar API" in the server card: the short way to a new version once the API is up. One question, then the code is uploaded (swapped in, health-checked, rolled back by itself if it does not start) and, only if ticked, the local SQLite database and files. It skips the server review, the settings check and the diagnosis; "Subir API" stays for a first upload or when settings are missing.

### Fixed
- Several web interfaces are also found when they are applications of one Angular workspace (one `package.json` and `angular.json` with `ng serve <name>`), not only when they live in separate folders. Each gets its own `ng serve` command and the port its `angular.json` fixes; libraries are ignored. "Buscar más interfaces" recognises them even if the main web was set up with `pnpm start`.

## [0.4.0] - 2026-12-05

### Added
- "Base de datos (scripts SQL)" in the server section: pick a folder of `.sql` files and they are uploaded and applied to the API's PostgreSQL database in name order, as the API's own database user. The database and user are read from the server's connection string.
- "Importar datos de mi base local": pick tables of the local Docker database (users and customers are pre-ticked), confirm by typing the service name, and they are copied to the server as INSERTs that skip existing rows. The temporary dump is removed locally and on the server.
- "Dar rol de administrador": gives the Administrator role to a registered user by email.
- The variables editor warns before saving when a `ConnectionStrings__*` value is a URL or a bare password instead of `Host=...;Database=...`.
- "Reemplazar si el servicio ya existe" in the advanced options of "Crear API nueva" (off by default): stops the old service and rewrites its systemd unit, `.env` and web server site, keeping a copy of each. The database, uploads and earlier versions are untouched. It asks for the service name, like "Subir API". The form checks the server first and says when the service already exists (and when it looks installed by hand, without stackdev's folder or `.env`).
- Creating an API is refused, before anything changes, when another web server site already answers to the domain, so a replacement never leaves two sites for one name.
- "Importar mi base SQLite y archivos" (and `stackdev db import-sqlite [--base X] [--si]`), for projects that use SQLite once the service exists. It picks the local database (the `Data Source` of the API settings, with size and date, or another file), makes a consistent copy with `VACUUM INTO` (no `sqlite3.exe` needed, the original is only read), counts per table the rows holding the local address (`api.url`) and rewrites them to `https://<domain>` in the copy only, checks that no "localhost" is left, shows the last EF Core migration and the warnings, and asks for the service name. The database and the uploads folder go over StackDev's own SSH connection; on the server the current database is backed up next to the previous versions, the service is stopped, `-wal`/`-shm` are removed, the new file gets the service user as owner, uploads that already exist are not overwritten, the service is started and checked, and if any step fails the previous database is put back and the uploads added by that run are removed. The temporary copy is always deleted.
- "Cambiar dominio": moves a running API to another domain (DNS and ports checked, site and certificate redone, the old HTTPS site kept aside as a backup, the project remembers the new domain). Refused when another site already answers to that domain.

- Several web interfaces (for example admin and public): `web.apps` lists the extra ones next to `web.url` (`web.name` names the main one). Detection finds every frontend (Angular and web profiles), keeps the public site as the main one and gives each other one its folder, start command and a free port. Each app with its own `start` runs hidden with its own log. The web is "running" only when all of them answer, "Start all" asks which to open (one, all or none), and the Web card has an "Abrir …" button for each interface (the header's browser button lists them too). A project that is already configured gets them with "Buscar más interfaces" on the Web card: it detects again, lists what is missing and adds it after asking, keeping everything already set.

### Changed
- The server check explains a service installed by hand (it exists in systemd but has no `/var/www/<service>` and no `.env` of stackdev) and says how to remove it before creating the new one, or to use "Reemplazar".
- The creation button is called «Crear API nueva» everywhere (the README and one message still said «Aprovisionar API nueva»).

### Fixed
- The server check printed `active` twice (`inactive` and `unknown`) when the service was stopped.

## [0.3.0] - 2026-11-02

### Added
- Busy ports are caught before the API or the web starts: you see who holds the port and choose another free port (saved in the configuration), one you type, closing the process, or using it as it is.
- Services that stop to ask something while running in the background (for example pnpm's "Y/n") are noticed: the card shows "waiting for your answer" with the question and offers to continue in a terminal.
- Running the mobile app asks which API it talks to: this PC, the server of the project or any address.
- Phones with wireless debugging (Android 11+) are found on the network and connected with no address to type; pairing needs only the six-digit code.
- Relocate a project whose folder was renamed or moved (its configuration and history follow it) and copy a project's configuration to another folder or when opening one that has none.
- The web is started with a temporary copy of its proxy file when it points to another API port than the one in use; the project's own file is never edited.

### Changed
- Windows' own message boxes are replaced by dialogs in the application's theme, and option lists have rounded rows.
- `dotnet run` is started with `--urls` so the API listens on the configured address instead of the one in `launchSettings.json`.
- The README (English and Spanish) and CONTRIBUTING describe the new features, the design rules and the release steps.

### Fixed
- The terminal no longer freezes the window with a large amount of output: it is sent in short slices and only as fast as the page draws it.
- Closing the tray menu or the window no longer shows "Cannot ... while a Window is closing".
- A phone that adb had already connected by itself was reported as not found.

## [0.2.0] - 2026-10-27

### Added
- Project profiles: Node (NestJS, Express, Fastify, Next.js, Nuxt, SvelteKit, Create React App, Vue CLI, Vite with React, Vue or Svelte) and Python (Django, FastAPI, Flask) are recognised from plain JSON files. Personal profiles go in `%APPDATA%\stackdev\profiles\` and are tried first. See `CONTRIBUTING.md` and `examples/profiles/go.json`.
- Credentials in the project panel can be reordered by dragging them.
- `examples/` with a complete `dev-menu.json`.

### Fixed
- The command line crashed at start-up because an option template used a `:`; every `stackdev` command works again.
- The last lines of a captured process could be lost.

### Changed
- All code comments are in English.
- The themed tray menu and open menu replace the Windows ones.

## [0.1.0] - 2026-10-24

First public release: local development panel and command line, and deployment of .NET APIs to your own server over SSH (upload with rollback, create an API, edit its `.env`, trial start, diagnose and repair the public address).
