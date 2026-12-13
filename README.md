<div align="center">

<table border="0" cellpadding="16">
  <tr>
    <td align="center" width="200">
      <img src="docs/assets/branding/logo.png" alt="PocketMC" width="180" />
    </td>
    <td align="center">
      <h1 style="border: none; margin-bottom: 10px;">PocketMC Windows</h1>
      <p><b>Local-first Minecraft server management, without the terminal mess.</b></p>
      <p>Create, run, update, monitor, back up, and share Minecraft Java and Bedrock servers from one native Windows desktop app.</p>
      <a href="https://github.com/PocketMC/pocket-mc-windows/actions"><img src="https://img.shields.io/github/actions/workflow/status/PocketMC/pocket-mc-windows/ci.yml?branch=master&style=flat-square&logo=github" alt="Build" /></a>
      <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet" alt=".NET 8" /></a>
      <a href="https://www.microsoft.com/windows"><img src="https://img.shields.io/badge/Windows-10%201809%2B%20%2F%2011-0078D4?style=flat-square&logo=windows" alt="Windows 10 1809+ / Windows 11" /></a>
      <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-22C55E?style=flat-square" alt="MIT License" /></a>
      <a href="https://github.com/PocketMC/pocket-mc-windows/releases"><img src="https://img.shields.io/github/v/release/PocketMC/pocket-mc-windows?style=flat-square" alt="Release" /></a>
      <a href="https://discord.gg/mWdMr8Mc2m"><img src="https://img.shields.io/badge/Discord-Join-%235865F2?style=flat-square&logo=discord" alt="Discord" /></a>
      <a href="https://www.reddit.com/r/PocketMC/"><img src="https://img.shields.io/badge/Reddit-r%2FPocketMC-%23FF4500?style=flat-square&logo=reddit" alt="Reddit" /></a>
      <a href="https://www.youtube.com/@OfficialPocketMC"><img src="https://img.shields.io/badge/YouTube-Watch-%23FF0000?style=flat-square&logo=youtube" alt="YouTube" /></a>
      <a href="https://www.buymeacoffee.com/sahaj33"><img src="https://img.shields.io/badge/Donate-BMC-%23FFDD00?style=flat-square&logo=buy-me-a-coffee&logoColor=black" alt="Buy Me A Coffee" /></a>
      <br><br>
      <a href="https://github.com/PocketMC/pocket-mc-windows/releases/latest/download/PocketMC-win-Setup.exe"><img src="https://img.shields.io/badge/Download-Setup.exe-0078D4?style=for-the-badge&logo=windows&logoColor=white" alt="Download Setup.exe" /></a>
    </td>
  </tr>
</table>

<br>

<video src="https://github.com/user-attachments/assets/29be43df-d57d-405e-b2f1-d49eecb7cf82" width="880" autoplay="autoplay"></video>

<br><br>

</div>

---

PocketMC is a native WPF/.NET 8 desktop app for hosting a local Minecraft server. It manages software downloads, isolated instances, app-managed Java and PHP runtimes, startup and shutdown, live metrics, logs, players, backups, cloud replication, add-ons, Playit.gg tunnels and a remote web dashboard all in one polished Windows UI.

Your servers reside on your machine, in the app root you select. PocketMC is not a cloud hosting service or a Minecraft client launcher.

Looking for another platform? See [PocketMC Linux & macOS](https://github.com/PocketMC/pocket-mc-linux-mac).

> **Release availability:** This README describes the source branch you are viewing. Features may not yet be available in the latest stable installer. See [Releases](https://github.com/PocketMC/pocket-mc-windows/releases) for shipped versions.

<br>

## Supported server software

<table border="0" align="center" cellpadding="8">
  <tr align="center">
    <td><img src="docs/assets/icons/vanilla.png" alt="Vanilla Java" height="60" /></td>
    <td><img src="docs/assets/icons/papermc.png" alt="Paper" height="60" /></td>
    <td><img src="docs/assets/icons/fabric.png" alt="Fabric" height="60" /></td>
    <td><img src="docs/assets/icons/forge.png" alt="Forge" height="60" /></td>
    <td><img src="docs/assets/icons/neoforge.png" alt="NeoForge" height="60" /></td>
    <td><img src="docs/assets/icons/bds.png" alt="Bedrock Dedicated Server" height="60" /></td>
    <td><img src="docs/assets/icons/pocketmine-mp.png" alt="PocketMine-MP" height="60" /></td>
  </tr>
  <tr align="center" valign="top">
    <td><sub><b>Vanilla Java</b></sub></td>
    <td><sub><b>Paper</b></sub></td>
    <td><sub><b>Fabric</b></sub></td>
    <td><sub><b>Forge</b></sub></td>
    <td><sub><b>NeoForge</b></sub></td>
    <td><sub><b>Bedrock (BDS)</b></sub></td>
    <td><sub><b>PocketMine-MP</b></sub></td>
  </tr>
</table>

<br>

## Features

<details>
<summary><b> &nbsp;Instance lifecycle</b></summary>
<br>

- Create isolated instances from the UI: server type, version, loader, seed, world type, gamemode, difficulty, player limit, EULA, custom world import.
- Start, stop, restart, and hard-kill servers from the dashboard or tray.
- Automated scheduled server reboots: daily maintenance times or recurring hourly intervals with staged in-game countdown warnings (`say`) and graceful cancellation.
- Graceful shutdown via RCON with a console-input fallback.
- Crash detection with sanitized output capture and optional auto-restart with backoff.
- Per-instance port conflict checks before launch.
- Geyser-enabled instances patch Bedrock listener ports before starting.
- Power management: Windows sleep is automatically prevented while a server is running.
- Per-instance auto-start on app launch.

</details>

<details>
<summary><b> &nbsp;Managed runtimes, zero Java headaches</b></summary>
<br>

- App-local Java provisioning through Adoptium: **Java 8, 11, 17, 21, and 25**.
- Automatic version selection based on Minecraft version:
  - 1.0 – 1.16.4 → Java 8
  - 1.16.5 → Java 11
  - 1.17 – 1.20.4 → Java 17
  - 1.20.5 – 1.21.x → Java 21
  - Calendar-versioned Minecraft 26.x → Java 25
- Java 25 downloaded in the background automatically. Older versions pulled only when a selected Minecraft version requires them.
- Custom Java path override for advanced users.
- PocketMine-MP uses an app-managed PHP 8.2 PM5 runtime, nothing to install globally.
- Managed downloads support retries, partial-file cleanup, staged promotion, and hash verification where upstream hashes exist.
- Missing bundled runtimes prompt for user confirmation before download or repair.

</details>

<details>
<summary><b> &nbsp;Dashboard, metrics, and console</b></summary>
<br>

- Live CPU / RAM / player metrics for running instances.
- Dynamic Geyser/Floodgate and Simple Voice Chat badges.
- Console output is buffered, sanitized, classified, and persisted across sessions.
- Persistent AI session summaries: cached in memory and dynamically synchronized without duplicate API token consumption.
- Seamless detail page navigation resumption: preserves active console or settings view when navigating between dashboard and settings.
- Stopped or crashed servers can still open a read-only last-session log view.
- Large logs are tailed, no loading a 500 MB log file into the UI.
- Console tools: filter, search, command input, session history.

</details>

<details>
<summary><b> &nbsp;Public access via Playit.gg</b></summary>
<br>

- Built-in Playit agent provisioning and setup flow (simplified two-step wizard).
- Managed Playit agent with SHA-256 verification, compatibility checks and automatic repair of missing or incompatible runtimes while retaining agent credentials.
- Dedicated Playit live binary console window with colorized logs, real-time search filtering, and copy controls.
- Automatic tunnel discovery for matching instance ports.
- Auto-creates tunnels for Java, Bedrock, Geyser, PocketMine, and Simple Voice Chat when possible.
- Interactive Ports Map with local ports, public addresses, roles, and live tunnel status.
- Clear states for offline agents, invalid tokens, unclaimed agents, pending allocations, and account limits.

</details>

<details>
<summary><b> &nbsp;Java & Bedrock cross-play</b></summary>
<br>

- Geyser and Floodgate are provisioned automatically during server creation for supported Java server types.
- If cross-play setup fails for a given version or loader, the server is still created and cross-play can be added later from Server Settings.
- Simple Voice Chat is detected via JAR presence in `mods/` or `plugins/`, config file, or log parsing, and its port is automatically included in the Playit tunnel map.

</details>

<details>
<summary><b> &nbsp;Mods, plugins, packs, and add-ons</b></summary>
<br>

- Modrinth browser for server-side mods, plugins, and modpacks.
- CurseForge browser via your own API key.
- Poggit integration for PocketMine plugins.
- Map browser for world downloads.
- Dependency resolution where provider metadata supports it.
- Java metadata scanning: Fabric, Quilt, Forge, NeoForge, Bukkit/Paper plugin metadata, icons.
- Add-on inventory: display names, versions, loader types, side-support labels, warnings, update status.
- Three-dot (`···`) context menus and right-click options for add-on cards with direct Windows Explorer navigation (`/select`) into add-on and plugin configuration directories.
- Enable/disable add-ons without manually renaming files.
- Manual add-on updates with compatibility checks and optional automatic update checks on server startup.
- Import Modrinth `.mrpack` modpacks and manage compatible server-side content.
- Bedrock `.mcpack`, `.mcaddon`, `.zip` ingestion with manifest parsing and automatic pack registration.
- Marketplace installs validate staged files, extensions, filenames, hashes, dependency failures, and unsafe modpack overrides.
- Browse, install, update, enable, disable and remove Java data packs from World & Files while the server is stopped, with Modrinth and CurseForge integration.
- Browse Java resource packs and configure the server resource-pack download URL and hash in `server.properties`.

</details>

<details>
<summary><b> &nbsp;Backups, cloud replication, and safe restore</b></summary>
<br>

- Manual and scheduled backups with retention pruning.
- Live-server backup: RCON save sync first, console save-command fallback.
- Locked and unsafe files (e.g. `session.lock`) skipped gracefully.
- Manifest entries include metadata, size deltas, checksums, and failure state.
- Cloud upload to **Google Drive**, **Dropbox**, and **OneDrive** with upload history and retention handling.
- Per-instance custom local and external-folder backup directories.
- Restore: checks ZIP integrity, validates checksums, extracts to staging, verifies world structure, backs up the current world, rolls back if apply fails.

</details>

<details>
<summary><b> &nbsp;Player and server controls</b></summary>
<br>

- Online player parsing for Java, Bedrock, and PocketMine log formats.
- Ban, op, whitelist, and runtime command actions from the player management page.
- Whitelist support for `whitelist.json` (Java), `allowlist.json` (BDS), and `white-list.txt` (PocketMine).
- Runtime setting application path for safer config changes while a server is running.

</details>

<details>
<summary><b> &nbsp;Instance version updates</b></summary>
<br>

- Offline update workflow with target version selection and Java runtime requirement checks.
- Compatibility warnings for tracked marketplace add-ons.
- Staged artifact replacement with supported add-on migration.
- Pre-update snapshots, journals, and locks for safe application.
- Rollback when an update fails mid-apply.

</details>

<details>
<summary><b> &nbsp;Instance import & export</b></summary>
<br>

- Export a complete instance (server files, world, add-ons, metadata) to a portable archive.
- Import an exported archive to restore or share an instance, or import an existing server folder.
- Cancellation support throughout the import/export flow.
- Java exports include `eula.txt`, server properties, whitelist, ops, bans, and other root files.

</details>

<details>
<summary><b> &nbsp;Remote Control Dashboard</b></summary>
<br>

- Browser-based dashboard for managing servers from any device with light and dark mode support.
- Start, stop, restart, view the live console, send commands, and manage players remotely.
- Optional HTTPS internet exposure via built-in **Cloudflare Quick Tunnels** or **Playit.gg HTTPS tunnels**, or restrict to LAN only.
- QR code generated for both local and public URLs, scan to open on mobile instantly.
- Configurable host port (default: 25580) and per-feature access controls (console commands, player actions).
- Granular multi-user permissions and per-instance access restrictions, enforced by the remote API for console, player actions, server settings, add-ons, file management, backups and lifecycle controls.
- Remote file browsing and editing, uploads, add-on management and backup operations, subject to granted permissions.
- Password-protected sessions with token lifetime configuration and active session visibility.
- **Discord integration:** link your Discord account and receive the public remote control URL directly in your DMs via the PocketMC Discord bot when a tunnel starts.
- Pairing authorization flow with revocable device sessions.

</details>

<details>
<summary><b> &nbsp;AI session summaries & crash analysis</b></summary>
<br>

Generate structured session summaries and actionable crash analysis from server logs using your own API key or a local endpoint.

Supported providers: **Google Gemini** (Gemini 3.x generation default), **OpenAI** (GPT-5 and o-series support), **Anthropic Claude**, **Mistral AI**, **Groq**, **Ollama / compatible local endpoint**

- Built-in Ollama Model Manager: discover local daemons, select installed models, pull recommended or custom models with progress and cancellation, and delete unwanted local models. Local endpoints do not require an API key; cloud endpoints may require authentication.
- Logs are preprocessed and sanitized (IPs, emails) before being sent. You own the API key and the provider choice.
- Desktop toast notifications alert you when a summary completes, with direct one-click opening into cached markdown reports.

</details>

<details>
<summary><b> &nbsp;Diagnostics</b></summary>
<br>

- Dependency health monitoring for required services and runtimes.
- Port diagnostics snapshots with conflict classification and recovery recommendations.
- Diagnostic reporting service for structured issue capture.
- Port conflict recovery suggestions and alternative port selection.

</details>

<details>
<summary><b> &nbsp;Windows integration and app polish</b></summary>
<br>

- Toast notifications for server online, Playit agent connection, Remote Control availability, and AI summary completion: each individually toggleable in App Settings.
- Tray integration, minimize-to-tray, and start-with-Windows.
- Start minimized to tray on launch option.
- Single-instance enforcement: launching the app a second time brings the existing window to the foreground.
- `pocketmc://` custom URI protocol for deep linking (e.g., Discord bot integration).
- Velopack update integration.
- Granular application settings backup, restore and reset, with migration safeguards for existing preferences and protected credentials.
- Keyboard shortcuts, screen-reader labels and accessible navigation.
- Interface language selection with English fallback, bundled Simplified Chinese and support for additional JSON language packs. See [localization](docs/features/localization.md).
- Windows UWP loopback helper for Minecraft Bedrock local access via `CheckNetIsolation.exe`.
- Mica, Acrylic, Wallpaper Blur, custom background images, Wallpaper Blur Intensity (0-120 px), Darkness & Dimming tint opacity (0-100%), and dynamic accent colors.
- Fully customizable Discord Rich Presence: toggle idle state, custom server name, online players, address/tunnel, engine icons, download button, and live in-app preview card.
- Hardware rendering optimizer: 120Hz/144Hz/240Hz display sync, GPU hardware acceleration, ClearType text, and skeleton loading states.
- Window geometry persistence: restores window position, size, and maximized state across sessions.

</details>

<br>

<details>
<summary><b> &nbsp;Download reliability &amp; network mirrors</b></summary>
<br>

- Configurable parallel download segments and concurrent file downloads, with single-stream fallback when a host does not support range requests.
- Optional download mirrors and custom mirror templates for restricted or slow networks; mirrors are disabled by default.
- Resume support for eligible single-stream downloads and integrity checks where expected hashes are available.
- Optional Maven mirror routing for Forge and NeoForge installer dependencies.
- See [Download Mirrors](docs/features/download-mirrors.md) for configuration and limitations.

</details>

<details>
<summary><b> &nbsp;In-app news &amp; announcements</b></summary>
<br>

- News page with cached project announcements, unread indicators, optional article popups and manual refresh.
- Validated plain-text articles with version and expiry filtering; cached articles remain available offline.
- See [Remote News](docs/features/remote-news.md) for the publishing format.

</details>

<br>

## Screenshots

### Desktop App

| | |
| :---: | :---: |
| **Dashboard**<br><img src="docs/assets/screenshots/screenshot-dashboard.png" width="420" alt="Dashboard" /> | **Console**<br><img src="docs/assets/screenshots/screenshot-console.png" width="420" alt="Console" /> |
| **Server Settings**<br><img src="docs/assets/screenshots/server-settings.png" width="420" alt="Server Settings" /> | **Backups**<br><img src="docs/assets/screenshots/screenshot-backups.png" width="420" alt="Backups" /> |
| **Mod Marketplace**<br><img src="docs/assets/screenshots/mod-marketplace.png" width="420" alt="Mod Marketplace" /> | **Mod Management**<br><img src="docs/assets/screenshots/screenshot-mod-management.png" width="420" alt="Mod Management" /> |
| **Plugin Management**<br><img src="docs/assets/screenshots/screenshot-plugins.png" width="420" alt="Plugin Management" /> | **Java Runtimes**<br><img src="docs/assets/screenshots/java-runtimes.png" width="420" alt="Java Runtimes" /> |
| **Public Tunnels**<br><img src="docs/assets/screenshots/tunnels.png" width="420" alt="Public Tunnels" /> | **Interactive Ports Map**<br><img src="docs/assets/screenshots/ports-map.png" width="420" alt="Interactive Ports Map" /> |
| **Remote Control**<br><img src="docs/assets/screenshots/remote-control.png" width="420" alt="Remote Control" /> | **Remote Permissions**<br><img src="docs/assets/screenshots/remote-control-permissions.png" width="420" alt="Remote Permissions" /> |
| **App Settings**<br><img src="docs/assets/screenshots/app-settings.png" width="420" alt="App Settings" /> | **About Page**<br><img src="docs/assets/screenshots/about.png" width="420" alt="About Page" /> |

### Themes

Custom background images and accent colors with different themes options, customise PocketMC like your imagination.

<img src="docs/assets/screenshots/themes-showcase.png" width="880" alt="PocketMC themes showcase — different accent colors and custom background images" />

### Remote Web Dashboard

| | | | |
| :---: | :---: | :---: | :---: |
| **Welcome**<br><img src="docs/assets/screenshots/mobile-welcome.png" width="220" alt="Web Dashboard - Welcome" /> | **Login**<br><img src="docs/assets/screenshots/mobile-login.png" width="220" alt="Web Dashboard - Login" /> | **Instances**<br><img src="docs/assets/screenshots/mobile-instances.png" width="220" alt="Web Dashboard - Instances" /> | **Home**<br><img src="docs/assets/screenshots/mobile-home.png" width="220" alt="Web Dashboard - Home" /> |
| **Console**<br><img src="docs/assets/screenshots/mobile-console.png" width="220" alt="Web Dashboard - Console" /> | **Players**<br><img src="docs/assets/screenshots/mobile-players.png" width="220" alt="Web Dashboard - Players" /> | **Backups**<br><img src="docs/assets/screenshots/mobile-backups.png" width="220" alt="Web Dashboard - Backups" /> | **File Management**<br><img src="docs/assets/screenshots/mobile-file-management.png" width="220" alt="Web Dashboard - File Management" /> |

<br>

## Installation

Download [`PocketMC-win-Setup.exe`](https://github.com/PocketMC/pocket-mc-windows/releases/latest) from the latest release and run it.

- Installs per-user, no admin rights required.
- .NET 8 Desktop Runtime is required and prompted automatically if missing.
- Java and PHP do not need to be globally installed. PocketMC provisions its own runtimes.
- Updates are handled through Velopack.
- Release automation also submits updates to the Windows Package Manager (WinGet) package `PocketMC.PocketMC` when configured. Package availability can be checked with `winget search --id PocketMC.PocketMC --exact`.

<br>

## Quick start

```
1.  Pick an app root folder      →  Stores instances, runtimes, backups, logs, and settings.
2.  Create an instance           →  Family, version, world settings, player limit, EULA.
3.  Start the server             →  Connect via localhost or LAN IP.
4.  (Optional) Add public access →  Link Playit.gg — PocketMC resolves or creates tunnels.
5.  (Optional) Install content   →  Modrinth, CurseForge, Poggit, or Bedrock add-on import.
6.  (Optional) Protect the world →  Manual / scheduled / external / cloud backups.
7.  (Optional) Remote access     →  Enable Remote Control — share the URL or scan the QR code.
8.  (Optional) Diagnose          →  Diagnostics, persistent logs, AI session summaries.
```

<br>

## System requirements

| | |
|---|---|
| **OS** | Windows 10 build 17763 (1809) or Windows 11 |
| **Architecture** | x64 |
| **RAM** | 4 GB minimum — 8 GB+ recommended |
| **Runtime** | .NET 8 Desktop Runtime |
| **Internet** | Required for first-run downloads, marketplace, cloud backups, updates, Playit.gg |

<br>

## Build from source

<details>
<summary>Expand</summary>
<br>

**Prerequisites:** Windows 10 1809+ or Windows 11 · .NET 10 SDK (see [`global.json`](global.json)) · an IDE compatible with the selected SDK, such as Visual Studio or JetBrains Rider, or the .NET CLI.

The application targets .NET 8 for Windows; the SDK used to build it is separate from its runtime requirement.

```bash
git clone https://github.com/PocketMC/pocket-mc-windows.git
cd pocket-mc-windows

dotnet restore
dotnet build PocketMC.Desktop.sln
dotnet test PocketMC.Desktop.sln
dotnet run --project PocketMC.Desktop/PocketMC.Desktop.csproj
```

For packaging, PocketMC uses Velopack. See [`CONTRIBUTING.md`](CONTRIBUTING.md) for the release packaging flow.


</details>
<br>

## Project structure

<details>
<summary>Expand</summary>
<br>

PocketMC Windows is engineered following strict **Clean Architecture** principles across 5 production projects and 5 dedicated test projects:

### Production Projects

| Project | Responsibility | Dependencies |
|---------|----------------|--------------|
| **`PocketMC.Domain`** | Enterprise business models, enums, pure value objects, path traversal validation (`PathSafety`), archive extraction contracts (`SafeZipExtractor`), and domain utilities. | *None (Zero external dependencies, completely UI-agnostic)* |
| **`PocketMC.Application`** | Use cases, business rules, service interfaces (`ILlmProviderFactory`, `IGeyserDetector`), and policy validations (`ModpackOverridePolicy`, `MarketplaceDownloadPolicy`). | `PocketMC.Domain` |
| **`PocketMC.Infrastructure`** | Concrete external implementations: Adoptium Java runtime provisioning, Playit.gg agent lifecycle, Cloud backup providers (Google Drive, Dropbox, OneDrive), AI clients (Gemini, OpenAI, Claude, Mistral, Groq, Ollama), server process management, port diagnostic probes, DPAPI security, and system telemetry. | `PocketMC.Application`, `PocketMC.Domain` |
| **`PocketMC.RemoteControl`** | Cross-cutting embedded ASP.NET Core web server, REST API, WebSocket live console streaming, pairing authorization, rate limiting, and Cloudflare/Playit HTTPS tunnel providers. | `PocketMC.Application`, `PocketMC.Domain`, `PocketMC.Infrastructure` |
| **`PocketMC.Desktop`** | WPF presentation layer (`Wpf.Ui`), MVVM ViewModels, XAML pages, window chrome, system tray integration, dialog coordinators, navigation, and DI composition (`Composition/ServiceCollectionExtensions.cs`). | All application projects |

### Dedicated Test Projects

| Test Project | Focus |
|--------------|-------|
| **`PocketMC.Domain.Tests`** | Tests domain models, entity validation, path safety, ZIP security, version string comparers, and serialization contracts in pure isolation. |
| **`PocketMC.Application.Tests`** | Tests use case workflows, policy rules, and business logic with mocked infrastructure dependencies. |
| **`PocketMC.Infrastructure.Tests`** | Tests external integrations: Java provisioning, backup providers, cloud OAuth/sync, telemetry, network port diagnostics, process management, and AI provider strategies. |
| **`PocketMC.RemoteControl.Tests`** | Tests embedded web server hosting, remote authentication, WebSocket streaming, rate limiting, and tunnel providers. |
| **`PocketMC.Desktop.Tests`** | Tests WPF ViewModels, UI navigation, dialog workflows, theme coordination, and XAML binding integrity. |

Run `dotnet test PocketMC.Desktop.sln` to execute the current test suite across all five layers. See [CI](https://github.com/PocketMC/pocket-mc-windows/actions) for build and test results.

</details>

<br>

## Contact & Support

- **Website:** [PocketMC](https://pocketmc.github.io/pocket-mc-website/)
- **Official Inquiries:** [contactdslabs@gmail.com](mailto:contactdslabs@gmail.com)
- **Community Discord:** [discord.gg/mWdMr8Mc2m](https://discord.gg/mWdMr8Mc2m)
- **Issue Tracker:** [GitHub Issues](https://github.com/PocketMC/pocket-mc-windows/issues)
- **Security Disclosures:** See [SECURITY.md](SECURITY.md) or email [contactdslabs@gmail.com](mailto:contactdslabs@gmail.com)

<br>

<div align="center">

<a href="https://www.buymeacoffee.com/sahaj33" target="_blank">
  <img src="https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png" alt="Buy Me A Coffee" height="38" />
</a>
<br><br>
<a href="https://deepwiki.com/PocketMC/pocket-mc-windows"><img src="https://deepwiki.com/badge.svg" alt="Ask DeepWiki"></a>

<br><br>

<sub>PocketMC runs servers on your Windows PC. It does not provide cloud hosting.<br>
Playit.gg, CurseForge, cloud providers, AI summaries, and Discord integration require their own accounts or API keys.</sub>

</div>
