# Changelog

This changelog is organized from newest to oldest and rewritten from release-to-release diffs, changed-file hotspots, commit scope, and the previous release notes. Each entry explains what changed, why it changed, and what users or maintainers should watch during upgrades.

## Diff Analysis Summary

- `v1.9.10...v1.9.11`: Adds the Modrinth/CurseForge Data Pack & Resource Pack browser and local SHA-1 import manager, upgrades Playit to `v2.1.0` (`playitd`) with hardened atomic updates and custom tunnel controls, implements live Bedrock hot backups and RCON-less Java console live backups with manual retention exemptions, introduces console command autocomplete, UI scaling (`75%–200%`), dashboard server hiding, chunked remote file uploads, updated AI provider catalogs, Windows 11 accent/theme synchronization, multi-language News + complete `zh-CN` localization, hardened download/mirror validation, critical server configuration fixes, and self-contained Velopack + WinGet release packaging.

- `v1.9.9...v1.9.10`: Adds in-app remote News, expands local Ollama model management, checks and repairs incompatible Playit runtimes, migrates settings to a structured format while retaining legacy compatibility, and fixes maximized-window restoration.

- `v1.9.8...v1.9.9`: Focuses on scheduled server reboot automation with in-game warnings, built-in Ollama local and cloud model manager with progress tracking, persistent AI session summaries, seamless detail page navigation resumption, add-on card three-dot context menus, Playit v1.0.10 agent upgrade with dedicated binary console, customizable Discord Rich Presence with live preview, wallpaper theme blur and dimming controls, process concurrency and file locking stabilization, window geometry remembrance, and centralized configuration architecture.
- `v1.9.7...v1.9.8`: Focuses on safe add-on inventory management (eliminated background auto-deletion), granular local add-on upload diagnostics with user-choice overrides, unified clean warning badges, accurate delta update download size calculation, and Windows auto-hide taskbar reveal support on maximized windows.
- `v1.9.6...v1.9.7`: 84 commits focused on multi-user remote control permissions, fluid responsive dashboard grid, real-time player activity tracking and gamemode persistence, automated AI server crash analysis, granular settings backup/restore, accessibility/keyboard navigation, and deep security/concurrency hardening.
- `v1.9.5...v1.9.6`: 90+ commits focused on system boot startup, importing existing server folders, advanced Playit HTTPS tunneling, modpack management overhaul (including .mrpack), and a massive UI/UX refactoring (splash screen, better console, progress bars).
- `v1.9.4...v1.9.5`: 50+ commits focused on Clean Architecture refactoring, automatic update flow, Remote Control security, Geyser/VoiceChat detection, and Google Drive backup reliability.
- `v1.9.3...v1.9.4`: 27 commits focused on custom accent colors, animated navigation, remote dashboard dark mode, Forge/NeoForge stabilization, and UI polish.
- `v1.9.2...v1.9.3`: 58 commits focused on Forge and NeoForge server support, Remote Control web dashboard implementation, automated add-on updates, server update rollback safety, telemetry, and desktop shell polish.
- `v1.9.1...v1.9.2`: 12 commits focused on desktop notifications, Discord linking polish, Remote Control permissions, Playit setup simplification, scroll reliability, export completeness, and release workflow stability.
- `v1.9.0...v1.9.1`: 5 commits focused on Discord integration, single-instance enforcement, QR code generation, and clipboard reliability.
- `v1.8.0...v1.9.0`: 36 commits focused on remote control dashboard, instance import/export, Phase 1 security hardening, and decoupled player management.
- `v1.7.7...v1.8.0`: 24 commits focused on safe instance version updates, persistent console history, marketplace hardening, custom backup destinations, Windows startup/tray behavior, and Discord Rich Presence.
- `v1.7.6...v1.7.7`: 10 commits focused on AI provider flexibility, Paper API v3 migration, creation wizard UX, console preprocessing, and dashboard polish.
- `v1.7.5...v1.7.6`: 19 commits focused on security hardening, custom wallpaper backgrounds, markdown/summary rendering, path safety, atomic writes, DPAPI/process safety, and expanded tests.
- `v1.6.2...v1.6.9`: 53 commits focused on player management, server settings profiles, Bedrock/PocketMine parity, add-on update workflows, runtime download gating, console intelligence, Playit agent stability, and production workflow cleanup.
- `v1.4.0...v1.5.4`: 120 commits focused on NeoForge support, marketplace dependency resolution, port reliability, cross-play networking, automated Playit setup, Java runtime lifecycle management, and release infrastructure.
- `v1.0.0...v1.4.0`: 39 commits focused on turning the early desktop shell into a broader multi-protocol server manager with Bedrock, PocketMine, diagnostics, graceful lifecycle handling, Velopack packaging, and stronger infrastructure.

---

## v1.9.11 - Data/Resource Pack Manager, Playit v2.1.0, Live Backups, Theme Sync & Hardening

### Summary

v1.9.11 delivers a major feature, security, and reliability milestone across `pocket-mc-windows`: it introduces a full Data Pack and Resource Pack browser/manager with SHA-1 local archive import, upgrades the Playit agent to `v2.1.0` (`playitd`) with isolated IPC sockets and atomic updates, adds live hot backups for Bedrock Dedicated Server and console-synced Java servers alongside manual backup retention exemptions, updates all AI provider catalogs, fixes Windows 11 accent/theming synchronization, adds console command autocomplete, UI scaling, dashboard server hiding, chunked remote uploads, full `zh-CN` localization, hardened verified downloads, critical `server.properties` fixes, and self-contained Velopack + WinGet release automation.

### Diff Basis

Compared the `v1.9.10` tag (`c5e0c41`) against `dev` (`4f75886`) plus final release-readiness hardening fixes (124+ commits, 330 changed files across Domain, Application, Infrastructure, RemoteControl, Desktop, and CI/CD workflows).

### Added

- **Data Pack & Resource Pack Browser and Manager (`#97`, `#117`)**
  - Added Modrinth and CurseForge browsing and installation for Java Data Packs (installed under `<world>/datapacks` and tracked in a dedicated manifest with world-aware enable/disable toggling and update checks).
  - Added Java Server Resource Pack management (`resource-pack`, `resource-pack-sha1`, `require-resource-pack` toggle, custom URL support, and marketplace update checking).
  - Added local `.zip` import pipeline with nested `pack.mcmeta` checks, `data/` vs `assets/` pack-type detection, ZIP integrity checks, SHA-1 Modrinth identification, engine-aware dependency resolution (`DependencyConfirmationWindow`), and overwrite prompts.
  - Added Server Type filtering to marketplace compatibility searches and unified in-place add-on/pack toggles without reloading settings pages.
- **Console Command Autocomplete & Dashboard Controls**
  - Added `CommandAutocompleteService` providing engine-aware command and argument suggestions for Vanilla, Paper/Spigot, Bedrock Dedicated Server, and PocketMine-MP.
  - Added dashboard server hiding (`Hide Instance` / `Unhide Instance`) and a `Show All (N hidden)` toggle bar.
  - Added configurable UI Scaling (`75%–200%`) in App Settings Appearance tab and reorganized App Settings into Essentials, Connections, and Maintenance sections.
  - Added `EnableServerRebootNotifications` toggle in App Settings.
- **Custom Playit Tunnel & Bedrock RakNet Transport**
  - Added per-instance `AutoCreatePlayitTunnel` toggle and optional `CustomTunnelAddress` override in New Server creation and Server Settings.
  - Added RakNet transport option for Bedrock Playit tunnels.
- **Automated Backup Retention Controls & Live Backups**
  - Added per-instance `EnableAutomatedBackupRetention` master toggle (preserving saved interval/keep-limit settings while disabling scheduling, pruning, and overdue warnings) and `ExcludeManualBackupsFromKeepLimit` toggle (exempting manual backups from deletion and keep-limit counts).
  - Implemented live Bedrock Dedicated Server hot backups (`save hold` / `save query` / `save resume`) with snapshot byte-length clamping and `level-name` traversal validation.
  - Added console stdin live backup sync (`save-off` / `save-all flush` / `save-on`) fallback for running Java servers without RCON configured.
- **Remote Control & Multi-Language News**
  - Added chunked file uploads in the Remote Control web dashboard and enforced multi-user permissions (`#110`).
  - Added multi-language remote News authoring with automatic language fallback and mirror failover.
- **WinGet & Self-Contained Packaging (`#115`)**
  - Added automated WinGet submission (`wingetcreate`) to the release pipeline.
  - Switched Velopack Release builds to `--self-contained true` multi-DLL packaging so users no longer need separate .NET 8 Desktop / ASP.NET Core runtime downloads.

### Changed

- **Playit Agent Upgrade to `v2.1.0`**
  - Upgraded `PlayitRuntimeManifest` from `v1.0.10` to `v2.1.0` (`playitd-windows-x86_64-signed.exe`) with pinned SHA-256 verification, `--socket-path \\.\pipe\pocketmc-playit-<pid>` IPC isolation, and verified `v2.1.0` STDERR log/invalid-secret detection.
  - Hardened replacement with `CheckingRuntime`/`UpdatingRuntime` startup race guards, serialized download claims, read-only attribute clearing, transient handle-lock retries around `File.Replace`, and automatic rollback on verification failure.
- **AI Provider Catalogs & API Handling**
  - Updated models and defaults across Google Gemini (`gemini-3.8-flash`, `gemini-4-*`), OpenAI (`gpt-6-luna`, `gpt-6.3-astra`, `gpt-6.2-sol`, `gpt-6.1-terra`, `gpt-5.6-*`, using `max_completion_tokens` and omitting `temperature` for GPT-5/6), Anthropic Claude (`claude-haiku-5-5`, `claude-sonnet-5-5`, `claude-opus-5-5`, `claude-fable-5-2`), Mistral AI (`mistral-large-latest`, `devstral-latest`), Groq (`openai/gpt-oss-20b`, `qwen/qwen3.8-27b`), and Ollama local/cloud catalogs.
  - Updated Gemini and Claude response extractors to skip `thought: true` and `type: "thinking"` blocks when extracting final answers.
- **Modrinth Modpacks & Telemetry**
  - Allowed importing Modrinth `.mrpack` modpacks that are mostly client-side (`#116`).
  - Updated primary telemetry proxy routing (`pocket-mc-proxy`) and first-run install/country reporting.

### Fixed

- **Windows 11 Accent Theming & Live OS Sync**
  - Fixed `AccentColorService` to resolve native Windows 11 `AccentPalette` swatches (`AccentLight2` in Dark mode, `Accent`/`AccentDark1` in Light mode) instead of dark raw DWM colorization colors.
  - Synchronized all WPF-UI accent `Color` and frozen `SolidColorBrush` tokens (`AccentButtonBackground`, `TextOnAccentFillColorPrimaryBrush`, `ToggleSwitch*`, `SliderThumb*`, `CheckBoxCheck*`, `NavigationViewSelectionIndicatorForeground`) using WCAG contrast foregrounds.
  - Fixed DWM Light/Dark border attributes on `MainWindow` and dialogs, updated titlebar badge contrast for Light mode, and hooked `WM_DWMCOLORIZATIONCOLORCHANGED` and `WM_SETTINGCHANGE` for instant accent and wallpaper updates.
- **Minecraft Server Configuration & Creation Rules**
  - Fixed `online-mode` defaulting to `false` when absent from `server.properties`; newly created and loaded servers now default `online-mode` to `true`.
  - Fixed `NewInstancePage` writing localized UI text or malformed `level-type` values into `server.properties`; selections now use invariant `Tag` values mapped accurately per engine and Minecraft version (`DEFAULT`/`FLAT` for Bedrock/PocketMine, `minecraft:normal`/`minecraft:large_biomes` for Java `>= 1.19`, legacy names for `< 1.19`).
  - Fixed PocketMine-MP whitelist saving (`white-list` instead of Bedrock's `allow-list`) and prevented writing BDS-only `server-portv6` into PocketMine `server.properties`.
  - Fixed raw `server.properties` saves clobbering GUI/metadata edits (`SaveMetadataOnly`) and fixed `pvp`/`allow-nether` case flipping, port validation, and malformed property escapes.
  - Stopped Forge `1.20.5+` Geyser provisioning from downloading incompatible NeoForge mod jars into Forge `mods/`.
- **Settings, Metadata & Security Hardening**
  - Fixed settings resetting on app restart, guarded remote `pocketmc.yml` URLs against scheme bypass, and added missing `AppSettings` fields (`Language`, `UiScaling`, `WallpaperBlurRadius`, `WallpaperTintOpacity`, `OllamaMode`, download mirror/thread settings) to `SettingsBackupService` export/restore.
  - Separated mutable runtime/UI state on `InstanceMetadata` (`Clone()`, `ClearRuntimeState()`, `ClearLocalUiState()`) so exports and imports never leak `LastScheduledRebootTime`, `SimpleVoiceChat*` tunnel state, `PinnedAt`, or `IsHidden`.
  - Contained add-on uninstall path traversal, blocked no-auth public Remote Control tunnels while permitting LAN host startup with clear warning banners, guarded remote file writes, fixed scheduled reboots cancelling themselves during stop, and eliminated shutdown hangs and UI-thread stalls.
  - Fixed CurseForge hash lookups and verified CurseForge modpack files, Floodgate digests, PocketMine PHAR digests, and Forge/NeoForge installer digests.
- **Download Pipeline & Runtime Provisioning**
  - Serialized concurrent downloads targeting the same file, validated HTTP digests and `ETag`/`Last-Modified` validators across ranged segments/resumes, bounded mirror fallback loops, refused plaintext `http://` mirrors, staged Bedrock BDS/pack and PHP runtime swaps atomically, and fixed Forge `win_args.txt` selection and exit-code handling.
- **Full-App Localization (`zh-CN`)**
  - Localized modal dialogs, `InfoBar` banners, progress dialogs, file pickers, and ViewModel status labels across `PocketMC.Desktop`, and synced `zh-CN.json` to 2,058 entries with zero missing keys or placeholder mismatches.

### Tests

- Expanded unit and integration test suites across Domain, Application, Infrastructure, RemoteControl, and Desktop (**1,460 tests passing in Release**: 108 Domain, 148 Application, 73 RemoteControl, 732 Infrastructure, 399 Desktop).

---

## v1.9.10 - Remote News, Ollama Management, Playit Repair & Settings Safety

### Summary

v1.9.10 adds an in-app News page with cached announcements and unread popups, extends local Ollama model management, validates and repairs the Playit runtime, and migrates settings without replacing existing user preferences. It also corrects restoration of maximized windows.

### Diff Basis

Compared the `v1.9.9` tag (`216b174`) with candidate source commit `af12ea6`. Temporary news showcase files added during development were removed before this endpoint and are not included as release content.

### Added

- **Remote News page and notifications**
  - Added a News page, native article renderer, and popup window for PocketMC announcements and service notices.
  - Added background synchronization at startup and every six hours, plus manual refresh. Eligible news is cached under the PocketMC local-data directory and remains available offline.
  - Added unread counts, local read acknowledgement, and metadata-controlled unread popups. Read state is written to the local cached article, not the repository copy.
- **Remote News format and validation**
  - Added a plain-text format with required metadata, version and expiry filters, and title, subtitle, heading, paragraph, list, warning, important, code, link, and divider content elements.
  - Remote names, metadata, content size, download URLs, and Git blob hashes are checked before eligible articles are cached; HTML and executable content are not rendered or run.

### Changed

- **Ollama Model Manager**
  - Reorganized local model management into Installed, Download, and Manual tabs.
  - Added local model deletion through Ollama's `/api/delete` endpoint. Installed local models can be selected; recommended and custom model pulls show progress and can be canceled.
  - Kept cloud model selection in App Settings and hid local download/manual-install controls in cloud mode.
- **Settings persistence and migration**
  - Added a version-3, sectioned camelCase `settings.json` representation while leaving the runtime `AppSettings` API and portable backup package version 1 unchanged.
  - Kept PascalCase compatibility properties for released builds and a sectioned sidecar snapshot so known changes from older builds can be merged without discarding newer fields.
  - Preserved unknown fields and protected credential payloads during conversion. DPAPI protection now leaves already protected v1/v2 payloads intact.
  - Existing version-1 PocketMC backups remain restorable and are written through the current settings serializer. Future or malformed settings/backup formats are rejected or protected from overwrite rather than silently downgraded.

### Fixed

- **Appearance preservation during settings migration**
  - One-time appearance flags are marked complete without replacing a completed user's saved backdrop, accent color, or wallpaper path with defaults.
- **Maximized-window restoration**
  - Deferred applying the saved maximized state until after the native window handle and sizing hook are installed. A saved maximized window is no longer restored as a large normal window when its saved dimensions match the work area.

### Improved

- **Playit runtime compatibility and repair**
  - PocketMC checks the installed agent runtime during startup and before connection. It attempts to repair missing, corrupt, or unsupported copies before the agent starts; existing agent credentials are retained.
  - Runtime replacement is staged and validated before promotion. The existing executable is backed up and restored if post-install verification fails.

### Build & Release

- Moved the Playit download URL and expected SHA-256 out of `pocketmc.yml` and `AppConfig` into `PlayitRuntimeManifest`, alongside the minimum supported version and platform filename. The application configuration no longer supplies a default release channel.

### Tests

- Added tests for News metadata/content parsing, remote synchronization and caching, and local read-state handling.
- Added Ollama model API tests, including deletion and pull behavior, and Playit runtime compatibility and failed-download-preservation tests.
- Expanded settings and credential tests for sectioned migration, legacy-build merging, future/corrupt format protection, backup restore, and idempotent DPAPI protection.

### Documentation

- Added a remote News publishing guide covering metadata, supported content, synchronization, cache, and read-state behavior; updated Playit runtime documentation.
- Refreshed README feature descriptions, screenshots, and the demonstration video link.

---

## v1.9.9 - Scheduled Server Reboots, Ollama Model Manager, Custom Discord RPC & Core Stabilization

### Summary

v1.9.9 is a comprehensive feature, stability, and performance release that introduces automated server reboot scheduling with in-game broadcast warnings, a built-in Ollama Model Manager for local and cloud AI models with real-time download progress, persistent session summarization caching, seamless navigation resumption between dashboard and detail pages, three-dot context menus and deep file exploration for server add-ons, an upgrade of the embedded Playit tunnel agent to v1.0.10 with a dedicated live console window, granular Discord Rich Presence customization with a real-time preview card, custom blur and dimming controls for wallpaper backdrop theming, server process stdin concurrency deadlock and file lock elimination, UI rendering optimizations with skeleton loading states and hardware acceleration, window geometry and maximized state persistence across sessions, and centralized single-source configuration.

### Diff Basis

The `v1.9.8...v1.9.9` diff spans 179 changed files (+12,139, -2,747) with enhancements across server lifecycle management, AI model orchestration, background schedulers, networking tunnels, Win32 rendering optimization, WPF UI responsiveness, desktop shell customization, crash diagnostics, and robust error recovery.

### Added

- **Scheduled Server Reboot & Maintenance Automation**
  - Added background `ServerRebootSchedulerService` that monitors running server instances and executes scheduled maintenance reboots via daily time of day (24-hour format) or recurring hourly interval modes.
  - Implemented in-game broadcast countdown warnings via the Minecraft `say` command and PocketMC console logging (`EmitConsoleOutput`) at staged thresholds (60s, 30s, 15s, 10s, 5s–1s) prior to reboot with configurable lead time.
  - Added end-to-end cancellation support passing `CancellationToken` through `RestartAsync`, allowing scheduled reboots to gracefully abort if a server stops or the application exits, and awaiting in-flight tasks during scheduler shutdown to prevent background restarts after exit.
  - Added dynamic summary label in Server Settings displaying upcoming reboot timing (e.g. "Daily at 04:00" or "Every 24 hours").
- **Built-in Ollama Model Manager & Cloud / Local Integration**
  - Implemented `IOllamaService` and `OllamaService` supporting local daemon management, model discovery, model pulling with real-time byte progress and transfer speed, model deletion, and cloud endpoint routing with Bearer authorization.
  - Added `OllamaModelManagerDialog`: dedicated in-app modal to inspect installed models, delete obsolete weights, and download curated models (`llama3.2`, `llama3.3`, `deepseek-r1`, `phi4`, `mistral`, `gemma2`) or custom tags with live progress.
  - Added live Ollama daemon status check and auto-population of installed models directly into the App Settings model selector.
  - Added actionable error detection and suggestions (e.g. recommending `ollama pull <model>` on missing models).
- **Persistent AI Session Summaries & Request Deduplication**
  - Enhanced `SessionSummarizationService` with in-memory caching and concurrent task deduplication (`_activeTasks`), preventing duplicate API token consumption when multiple requests trigger for the same instance.
  - Added reactive lifecycle events (`SummarizationStarted`, `SummarizationCompleted`) keeping the console AI panel synchronized across navigation events.
  - Added instant panel reopening in `ServerConsolePage` showing cached markdown summaries without re-running analysis.
- **Seamless Detail Page Navigation Resumption**
  - Updated `AppNavigationService` to retain active server detail page context (such as Console or Settings) when transitioning to outer shell views (e.g. App Settings, Tunnels) and automatically resume the active detail view upon navigating back to the Dashboard.
- **Add-on Card Three-Dot Context Menu & Deep Directory Navigation**
  - Replaced cluttered card action buttons with a compact three-dot (`···`) options menu and right-click context menu across mods, plugins, behavior packs, and resource packs.
  - Enhanced `OpenFolderCommand` to navigate into dedicated plugin/mod data folders or highlight the specific file directly in Windows File Explorer via `/select` argument.
- **Playit Agent v1.0.10 Migration & Live Binary Console**
  - Upgraded embedded Playit agent binary from v0.17.1 to v1.0.10 with verified SHA-256 integrity hash verification.
  - Introduced `PlayitConsoleWindow`: dedicated live streaming log console with real-time text search filtering, colorized formatting (`PlayitLogFormatter`), monospace typography, auto-scroll toggle, log clearing, and copyable text.
  - Added auto-healing agent ID tracking and settings synchronization via `POST /v1/agents/rundata`.
  - Added tunnel limit detection and reporting upon allocation timeouts.
- **Customizable Discord Rich Presence Controls & Live Preview**
  - Added granular Discord Rich Presence configuration options in App Settings:
    - Master toggle for Discord RPC
    - Toggle showing Idle state vs clearing presence
    - Toggle showing custom server instance name vs generic title
    - Toggle showing online player count and server capacity
    - Toggle showing server connection address / tunnel (mutually exclusive with version/engine display)
    - Toggle showing server platform and Minecraft version
    - Toggle showing server software platform logo (Paper, Purpur, Fabric, Forge, NeoForge, Bedrock, PocketMine, Vanilla)
    - Toggle showing "Download PocketMC" profile action button
  - Implemented an interactive live preview card dynamically reflecting the configured Discord Rich Presence cards in real time.
- **Wallpaper Theme Customization (Blur & Dimming Controls)**
  - Added configurable sliders in App Settings for Wallpaper Blur (Fake Mica) theme:
    - Blur Intensity slider (0 to 150 radius; returns crisp unblurred image directly at 0)
    - Darkness / Tint Opacity slider (0% to 95%)
  - Implemented real-time overlay tint updating (`UpdateTintOverlay`) without costly background bitmap re-renders.
  - Added a one-click "Reset Effects" button restoring default visual parameters.
- **Window Geometry & State Remembrance**
  - Implemented automatic persistence and restoration of windowed dimensions (`WindowWidth`, `WindowHeight`) and maximized window state across application restarts and system tray transitions.
  - Added DPI scaling isolation on `MainWindow` via `LayoutTransform` inverse scaling to prevent visual clipping on non-standard monitor DPI configurations.
- **Hardware Rendering & High-Refresh Display Optimization**
  - Introduced `HardwareRenderingOptimizer` configuring high-refresh-rate display synchronization (120Hz/144Hz/240Hz), process-level GPU hardware acceleration, RDP hardware acceleration flags, device pixel snapping, and ClearType text formatting.
  - Added idle-priority pre-warming for core shell views (`AppSettingsPage`, `TunnelPage`, `JavaSetupPage`, `AboutPage`, `RemoteControlPage`) to eliminate first-load navigation hitches.
- **Windows Registry Uninstall Metadata Synchronization**
  - Added `UninstallMetadataRegistrationService` to synchronize Windows Add/Remove Programs uninstall registry metadata (Publisher, URLInfoAbout, URLUpdateInfo, HelpLink, Comments) directly from `AppConfig`.
- **Responsive Community & Contributor Showcase**
  - Overhauled About page with dedicated responsive cards for Co-Founders, Contributors, Helpers, and Donators.
  - Added asynchronous GitHub avatar fetching with in-memory bitmap decoding and caching.
  - Standardized links for documentation, feedback forms, Buy Me a Coffee, Discord, Instagram, YouTube, and Reddit.

### Changed

- **Server Settings Restart & Recovery Tab**
  - Renamed "Fault Tolerance" tab to "Restart & Recovery" to unify crash recovery and scheduled maintenance configurations.
  - Enabled quick save on `Enter`: pressing Enter in settings text fields immediately commits the binding, unfocuses the field, closes the MOTD editor if open, and executes the save command (while safely excluding search filter inputs).
  - Widened compact numerical input fields (port, max players, restart delay, reboot hours) and disabled clear button adorner overlays to prevent text obscuration.
- **Playit Agent Process Handling & Timeouts**
  - Replaced legacy `--stdout` argument with combined STDERR and STDOUT streaming into a unified tracing parser.
  - Increased tunnel address allocation polling timeout from 10 seconds to 30 seconds with exponential backoff to accommodate Anycast edge routing latency.
- **Crash Diagnostics & Action Styling**
  - Introduced `AiActionButtonStyle` with high-contrast royal blue (`#0066D6`) appearance, bold typography, and hand cursor.
  - Integrated direct "Analyze with AI" button into the Server Console crash banner.
  - Replaced floaty mouse-wheel animation stepping in `ScrollViewerHelper` with immediate, responsive 1:1 wheel stepping.
- **AI Model Catalog & Provider Resilience**
  - Updated Google Gemini provider to 3.x generation models (`gemini-3.8-flash` as default, `gemini-3.7-flash`, `gemini-3.6-flash`, `gemini-3.5-flash`, `gemini-3.5-flash-lite`).
  - Updated default Ollama model to `qwen3:8b` and standardized chat URL endpoint normalization.
  - Added structured HTTP error formatting in `BaseLlmProvider` for 401 Unauthorized, 404 Not Found, and 429 Rate Limiting.
  - Updated OpenAI catalog with GPT-5 and o-series model options.

### Fixed

- **Server Process Stdin Concurrency & Pipe Deadlocks**
  - Guarded `ServerProcess.WriteInputAsync` with `SemaphoreSlim(1, 1)` and added structured exception handlers for `ObjectDisposedException`, `InvalidOperationException`, and `IOException`, eliminating concurrency crashes during simultaneous command dispatch.
  - Wrapped background player list command execution in `ResourceMonitorService` inside isolated try-catch tasks to prevent unhandled exception propagation.
- **Server Properties File Lock Exceptions**
  - Updated `ServerConfigurationService.LoadRawProperties` to open `server.properties` with `FileShare.ReadWrite`, preventing file locking collisions when reading properties while the server process is running.
- **Bedrock Dedicated Server Online Detection & Command Syntax**
  - Updated online state detection to match "Server started" case-insensitively alongside "Done (", resolving state detection failures on Bedrock Dedicated Server.
  - Removed enclosing square brackets from scheduled reboot warning messages sent via `say` to prevent syntax parsing errors on Bedrock BDS.
- **Remote Control Credential Wipe & Settings Migration**
  - Resolved an issue in `RemoteControlSettingsViewModel` where saving settings without updating passwords could overwrite or clear existing credential hashes and protected payloads.
  - Added automatic migration to AppSettings Schema Version 2, normalizing user lists, allowed instance collections, default ports, and security stamps.
  - Added corrupted settings file recovery: creating timestamped `.corrupted.bak` rescue snapshots upon deserialization failure rather than silently overwriting configuration.
- **Dialog Threading & Premature Dismissal Safety**
  - Added thread-safe dispatcher checks in `AppDialog.ShowResult`, ensuring background threads cleanly marshal dialog invocations to the UI thread.
  - Dynamically resolved dialog parent ownership to the active topmost modal window (such as progress windows) rather than always defaulting to MainWindow, preventing z-order and modality inversion.
  - Implemented `SafeClose()` in `AppDialogWindow` to defer dismissal until after `ContentRendered` has executed, preventing crash conditions during rapid dialog close events.
- **Marketplace Authentication & Filter Handling**
  - Handled CurseForge HTTP 401/403 responses by throwing `CurseForgeApiKeyException` with clear guidance rather than returning dummy error records.
  - Fixed mod loader and Minecraft version filtering logic in `CurseForgeService` and `ModrinthService` to correctly handle "Any" selections.
  - Added empty-state visual placeholders and API key setup notifications in Map and Plugin browser pages.
- **Ollama API Key Requirement Exemption**
  - Exempted local Ollama configurations from mandatory API key validation in App Settings and server console analysis.

### Improved

- **Skeleton Loading & Perceived Performance**
  - Integrated skeleton loader placeholders across Java runtimes, PHP runtimes, Ports Map, Active Tunnels, Marketplace browsers, Player Management, and Server Settings to eliminate micro-stutters and perceived loading latency on lower-end systems.
  - Fixed skeleton placeholder layout overlap and visibility binding conflicts.
- **Add-on Installation & World Import Feedback**
  - Added asynchronous progress feedback and enhanced error handling in `SettingsAddonsVM` and `SettingsWorldVM` during file imports.

### Removed

- **Obsolete Window Theming & Navigation Overhead**
  - Removed `WindowsCornerService.cs` (legacy Windows 10 rounded corner interop).
  - Removed `AnimatedNavIndicatorBehavior.cs` (high-overhead navigation line animation).
  - Removed temporary and development-only release channel settings.

### Internal / Architecture

- **Centralized Single-Source Configuration (`pocketmc.yml` & `AppConfig`)**
  - Centralized all 19 server software provider APIs, backend auth proxies, telemetry endpoints, health check probes, community URLs, and agent binary hashes into `pocketmc.yml`.
  - Added embedded configuration fallback compiling `pocketmc.yml` directly into `PocketMC.Infrastructure` assembly.
  - Integrated MSBuild metadata injection and Velopack packaging parameters linked to centralized configuration.

### Tests

- Added comprehensive unit test suites covering:
  - `ServerRebootSchedulerServiceTests`: Daily and interval schedule calculations, countdown warnings, and cancellation tokens.
  - `PlayitAgentServiceLogParsingTests` & `PlayitApiClientTests`: v1.0.10 log patterns, agent rundata parsing, and secret recovery.
  - `SettingsManagerSecurityTests`: Rescue backup generation for corrupted settings JSON and schema version 2 migration.
  - `ServerCrashDetectorTests`: ModSorter dependency error identification and trailing worker `/INFO]` log skipping.
  - `ServerProcessManagerTests`: Concurrent stdin stream write locking.
  - `CurseForgeServiceSecurityTests`, `ModrinthServiceMetadataTests`, `DependencyResolverTests`: Marketplace authentication, filtering, and dependency resolution.
  - `RemoteSettingsTests`: Remote Control credential retention and multi-user profile migrations.
  - `SessionSummarizationServiceTests`: Verification of session summarization state, caching, and task retrieval.
  - `SettingsAddonsViewModelDisplayTests`: Addon card context menu interactions, enable/disable toggling, and file exploration.
  - `AppNavigationServiceResumptionTests`: STA-threaded validation of detail page resumption across navigation stacks.
  - `OllamaModelsTests`: Serialization, tag normalization, and human-readable byte size formatting.
  - `OllamaServiceTests`: Daemon health checking, model listing, pulling with progress, and cloud authorization.

---

## v1.9.8 - Safe Addon Management, Accurate Validation & Shell Polishing

### Summary

v1.9.8 is a stability and refinement release that stops background auto-deletion of unrecognized or incompatible mods and plugins, adds an interactive user-controlled cleanup banner, introduces specific diagnostic dialogs for local add-on imports with override options, streamlines add-on cards with a single lightweight warning icon badge and tooltip, fixes Velopack delta update size reporting, and restores Windows auto-hide taskbar functionality when PocketMC is maximized.

### Diff Basis

The `v1.9.7...v1.9.8` diff represents improvements across add-on lifecycle handling, upload diagnostics, UI/UX badge consolidation, update telemetry accuracy, and Win32 desktop shell interop.

### Added

- **Accurate Diagnostic Dialogs for Local Add-on Uploads**
  - Added comprehensive multi-loader and plugin metadata scanning during local file uploads (`AddModAsync` and `AddPluginAsync`) across all supported Java server types (Paper, Fabric, Forge, NeoForge, Purpur, Spigot, Bukkit).
  - Replaced generic "Missing Metadata" popups with exact diagnostic reasons: `Incompatible Mod Loader` (e.g. Forge on Fabric), `Invalid Mod` (Bukkit plugin in mods folder), `Incompatible Add-on` (mod uploaded to plugins folder), `Client-Only Mod`, `Incompatible Minecraft / Loader Version`, and `Corrupt JAR Archive`.
  - Added user choice dialogs allowing server administrators to bypass warnings and install add-ons anyway instead of blocking installation.
- **One-Click Incompatible Add-on Removal Banner**
  - Added a lightweight notification banner on the Add-ons page when incompatible items are detected, providing a safe one-click option to remove incompatible files or keep them.
  - Added an instance-level "Don't ask again" preference stored directly in `instance.json` metadata.
- **Windows Auto-Hide Taskbar Support on Maximize**
  - Implemented `WM_GETMINMAXINFO` handling via Win32 `HwndSource` hook in `MainWindow`, detecting auto-hide taskbar state with `SHAppBarMessage` and reserving a 2-pixel margin on the docked edge.
  - Allows the Windows Auto-Hide Taskbar to smoothly slide up on mouse hover even when PocketMC is maximized across any monitor or DPI scaling setting.

### Changed

- **Unified Lightweight Warning Badges**
  - Replaced redundant client-only badges and large warning banners with a single compact `[ ⚠ ]` warning icon badge.
  - Styled warning badges with native lightweight card background (`ControlAltFillColorTertiaryBrush`), removing dark muddy yellow colors.
  - Added informative hover tooltips (`IncompatibleToolTip`) displaying the exact reason and required environment on hover.
- **Dynamic Delta Update Download Size Calculation**
  - Updated `UpdateService` to dynamically calculate and report the true download size by summing `info.DeltasToTarget` rather than hardcoding the full 35.6 MB installer size.

### Fixed

- **Eliminated Background Add-on Auto-Deletion**
  - Removed all background `File.Delete` operations from `AddonInventoryService`, ensuring PocketMC never silently deletes user mods, plugins, or third-party add-ons from disk.

---

## v1.9.7 - Multi-User Remote Control, Fluid Grid Dashboard, AI Crash Analysis & Core Hardening

### Summary

v1.9.7 is a major release introducing multi-user profiles and granular permissions for Remote Control, a completely redesigned fluid responsive dashboard grid with game-launcher aesthetics, automated AI crash analysis, real-time player activity log parsing and gamemode persistence, granular configuration backup/restore/reset tools, full keyboard navigation and accessibility across all dialogs, suggested port recovery in conflict dialogs, and deep security and concurrency hardening across all server lifecycles.

### Diff Basis

The `v1.9.6...v1.9.7` diff represents 84 commits focused on multi-user remote control architecture, responsive UI modernization, real-time player management, automated AI diagnostics, settings portability, security and credential protection, and solving core concurrency, memory, and lifecycle stability remediations.

### Added

- **Remote Control Multi-User Profiles & Granular Permissions**
  - Added full multi-user profile management in Remote Control, allowing creation of sub-users with individual credentials (username/password), custom avatar accent colors, duplicate username collision protection, and granular permission sets.
  - Implemented granular capability toggles per user: Console Access, Remote File Manager, Addon Manager, Backup Operations, Server State Control, and Server Settings modification.
  - Added permission scoping allowing sub-user access to either all server instances or strictly selected individual instances.
  - Overhauled credential input in `IDialogService` and `PasswordPromptDialogWindow` to support dual-field username/password authentication with validation against admin or duplicate username conflicts.
- **Remote Web Dashboard Overhaul**
  - Modernized the web UI with top-bar tab navigation, floating animated snackbar notifications (replacing disruptive error banners), and remote file upload capabilities.
  - Expanded desktop view container width to 1200px for multi-column instance layouts and optimized mobile responsive layouts (including iOS Safari viewport scaling and auto-zoom prevention).
  - Added full-color status icons, skeleton loaders, and a live WebSocket log streaming channel with backpressure handling.
- **Fluid Responsive Dashboard Grid**
  - Redesigned Desktop Dashboard instance cards from fixed-width static tiles into a fluid, responsive auto-fitting grid layout that dynamically scales to any display size with game-launcher grade aesthetics.
  - Enhanced instance cards with sleek status indicators, real-time metrics badges, and smooth hover animations.
- **Real-Time Player Activity & Live Gamemode Persistence**
  - Added high-performance, non-blocking `PlayerActivityLogParser` supporting join and leave events across Java (Vanilla, Paper, Fabric, Forge, Spigot), Bedrock (BDS, XUIDs), and PocketMine-MP.
  - Live player connect/disconnect logs immediately (0 ms) update online player management and dashboard card player badges without waiting for polling intervals.
  - Continuous process-level tracking of player gamemodes from console events (`/gamemode`, `/gm`, aliases) and `/data get entity` responses, maintaining persistent dropdown state across page navigation and server reconnects.
  - Implemented in-place online player synchronization avoiding UI dropdown resets and maintaining player list state integrity.
- **Automated AI Server Crash Analysis**
  - Integrated automated AI-powered root-cause crash analysis when servers exit unexpectedly with crash signatures or error codes.
  - Generates clear, actionable crash explanations and recommended fixes directly in the server crash dialog.
- **Granular Settings Backup, Restore & Reset**
  - Added configuration backup and recovery tools in App Settings, allowing users to export selective categories into portable JSON backups.
  - Added granular category restore (e.g. restoring API keys, paths, or behaviors without overwriting other settings) and factory reset capabilities.
- **Full Keyboard Navigation & Accessibility Overhaul**
  - Implemented comprehensive keyboard shortcut navigation across all main views (`Ctrl+1` through `Ctrl+6`, `Ctrl+,` for Settings, `Ctrl+N` for New Instance, `Ctrl+R`/`F5` for Refresh).
  - Added console shortcuts (`/` to focus command bar, `Ctrl+F` to search logs, `Ctrl+L` to clear, Up/Down arrow history navigation).
  - Added modal dialog cycle tab navigation (`PageUp`/`Escape` to navigate backward/cancel, `PageDown` forward).
  - Added full `AutomationProperties.Name` support across interactive controls for screen readers and accessibility tools.
  - Enabled mouse back/forward button navigation support across application views.
- **Suggested Port Recovery in Conflict Dialogs**
  - Integrated `PortRecoveryService` into port conflict dialogs, automatically probing the local network and suggesting free, alternative port options with one-click resolution.
- **DS LABS Branding & Organization Section**
  - Added dedicated DS LABS organization card and website link (`https://ds-labs-portfolio.vercel.app`) in the About page.

### Changed

- **Security & Password-Masked Fields (CurseForge & AI)**
  - Replaced plain text input fields for CurseForge API Keys and AI Provider API Keys with secure password-masked controls (`PasswordBox`), preventing accidental exposure on screen shares or recordings.
- **Dynamic Remote Configuration via GitHub API**
  - Refactored `AppConfig` to load `pocketmc.yml` dynamically from the GitHub Contents API, bypassing CDN edge caching while preserving local binary version strings.
  - Implemented a 3-tier config hierarchy: Disk Cache $\rightarrow$ Embedded Baseline $\rightarrow$ Static Defaults.
- **Status Notification Auto-Dismissal**
  - Desktop status notifications and snackbar alerts automatically dismiss after 5 seconds while remaining manually dismissible.
- **Branding Standardization**
  - Standardized all product naming to "PocketMC" across the entire codebase, UI strings, documentation, and tests.

### Fixed

- **Concurrency & Session Log Synchronization**
  - Fixed race conditions during concurrent stdout/stderr streams by synchronizing log writers with `_sessionLogLock` in `ServerProcess`.
- **Process File Handle Leaks & Lifecycle Management**
  - Explicitly disposed replaced historical server processes in `ServerProcessManager` to prevent open file handle accumulation.
- **UI Deadlocks on Server Crashes**
  - Made server crash dialog invocation asynchronous to eliminate UI deadlocks during abnormal server terminations.
- **Network & Proxy Exception Sanitization**
  - Sanitized internal proxy URLs, socket errors, and backend hostnames from user-facing error dialogs in Google Drive backup, Playit provisioning, and cloud storage providers.
- **Playit Status API Endpoint**
  - Updated `PlayitStatusService` to use the official `status.playit.gg` API endpoint rather than deprecated routes.
- **Modpack Rule Flexibility & Metadata Tolerance**
  - Prevented deletion of valid mod files lacking metadata during modpack installations.
- **Whitelist File Corruption Safety**
  - Added defensive parsing and fallback recovery for corrupted or locked server `whitelist.json` files.
- **LAN IP Detection & Fallbacks**
  - Improved primary LAN IP resolution and fallback handling when multiple network adapters are active.
- **Telemetry Deduplication**
  - Added machine ID hashing to prevent duplicate install counts in telemetry reports.
- **Comprehensive Master Test Suite Refactoring**
  - Refactored all test fixtures and mocks to achieve a 100% pass rate across 876 unit and integration tests.

---

## v1.9.6 - Modpack Import, System Boot, Server Imports & Massive UI Refactoring

### Summary

v1.9.6 is a massive update introducing core quality-of-life features like importing existing server folders, transferring root directories, and configuring servers to start automatically on system boot. It overhauls the modpack import system (adding `.mrpack` and better NeoForge support), and brings a UI/UX redesign featuring a new splash screen, improved console logging, enhanced progress dialogs, and a refined new instance creation flow.

### Diff Basis

The `v1.9.5...v1.9.6` diff represents over 90 commits focused on major workflow improvements (importing, root transfer, system startup), Playit tunneling reliability (HTTPS remote control, automatic agent recovery), and extensive UI polishing across the entire desktop application.

### Added

- **Server Import & Transfer**
  - Added support for importing existing Minecraft server folders directly into PocketMC.
  - Added the ability to change or transfer the root directory of a server instance.
- **System Boot Automation**
  - Introduced the "System Boot Startup" feature to automatically launch the application and designated servers when Windows starts.
- **Advanced Tunneling (Playit)**
  - Added support for HTTPS tunnels for Playit remote control.
  - Implemented automatic Playit agent ID recovery and removed the strict agent ID parameter requirement.
- **Modpack & Plugin Overhaul**
  - Added support for importing `.mrpack` (Modrinth) modpacks.
  - Vastly improved Forge and NeoForge modpack parsing and management.
  - Added fingerprint-based mod version lookups.
  - Added a dedicated Paper build selection option on the instance creation page.
- **UI/UX Enhancements**
  - Added a Splash Screen before app launch to improve perceived startup time and UI responsiveness.
  - Added dedicated progress bars for backup creation and instance updates.
  - Added support for pinning instance cards and reorganized the dashboard order by instance creation date.
  - Improved MOTD rendering and editing capabilities.
  - Overhauled the console UI with new fonts, better filtering, and custom coloring.
  - Improved the Identity & Performance, Version & Updates, Gameplay Rules, and World & Files tabs.
- **Automation & CI/CD**
  - Implemented GitHub Actions for Beta and Release workflows with interactive Discord alert embeds (buttons and banners).
  - Adopted sequential beta versioning directly from git tags.

### Changed

- Completely refactored the file structure and resolved config resource loading across assemblies.
- Refactored the New Instance page and the Addon Update dialog for better clarity and rendering.
- Re-styled instance badges and adjusted the empty dashboard state.
- Changed the CurseForge link to redirect directly to the API key settings page.
- Re-ordered the DI service registrations for instance management.

### Fixed

- Fixed a critical file lock crash that could occur during server operations.
- Fixed an issue where the temporary directory was incorrectly selected or assigned as the root directory.
- Fixed vanilla server version parsing from the internal `version.json`.
- Fixed NeoForge/Forge version string sorting bugs by introducing a custom `VersionStringComparer`.
- Fixed UI rendering issues with mica/acrylic themes and warning/normal dialog windows.
- Fixed emoji rendering issues in the "What's New" dialog.
- Fixed scrolling behavior in the AI summary pages.
- Restricted `.jar` renaming exclusively to Vanilla, Fabric, and Paper servers to prevent modloader corruption.
- Resolved various test failures related to `PromptPasswordAsync` and `ModpackService`.

---

## v1.9.5 - Automatic Updates, Clean Architecture & UX Improvements

### Summary

v1.9.5 brings significant architectural improvements by restructuring the application into Clean Architecture with `PocketMC.Domain`, `PocketMC.Application`, and `PocketMC.Infrastructure`. It introduces an automatic update startup flow, adds native detection for Geyser and SimpleVoiceChat, and improves user security by introducing a mandatory password setup prompt when enabling Remote Control. Additionally, the Playit Agent setup has been delayed to not block the initial dashboard experience.

### Diff Basis

The `v1.9.4...v1.9.5` diff focuses on major architectural refactoring (moving to Clean Architecture), automatic updates, Remote Control security enhancements, Bedrock/proxy port detection, image processing refactoring, and Playit setup flow optimizations.

### Added

- **Clean Architecture Restructuring**
  - Restructured the project to follow Clean Architecture principles, separating core business logic into `PocketMC.Domain` and external integrations into `PocketMC.Infrastructure`.
  - Moved AI providers (Gemini, etc.) to the Infrastructure layer.
- **Automatic Updates**
  - Added a lightweight `StartupUpdateWindow` to handle checking and downloading updates synchronously before opening the main application window (if enabled in settings).
- **Remote Control Security**
  - Added a password prompt when toggling Remote Control "ON" for the first time, ensuring users either set a password or explicitly opt-out, preventing accidental insecure tunnel exposure.
- **Bedrock & Voice Chat Support**
  - Integrated `GeyserDetector` and `SimpleVoiceChatDetector` to seamlessly identify Bedrock bridge proxies and voice chat add-ons, automatically configuring their required ports in the Preflight Service and Dashboard.
- **Cloud Backup Reliability**
  - Added a fallback proxy URL for Google Drive backup operations so backup requests can retry through a secondary endpoint if the primary proxy path fails.
  - Introduced a shared proxy-posting helper for backup requests to keep retry behavior consistent across Google Drive backup operations.
- **Application Services**
  - Registered the new `WhatsNewService` in the dependency injection container.
  - Registered `InstancePortUpdateService` so server startup retry flows can update instance ports dynamically.

### Changed

- **Playit Setup Flow**
  - Delayed the Playit setup wizard so it no longer blocks the dashboard on fresh launch. Users can now complete the setup from the Tunnel page when they are ready.
- **Image Processing**
  - Extracted image cropping logic into a dedicated `ImageProcessingService` for reusability and cleaner architecture.
- **Telemetry Proxy Configuration**
  - Updated telemetry to use the latest production proxy base URL.
  - Simplified telemetry posting so telemetry events post directly to the primary proxy endpoint without fallback handling.
- **Server Startup & Port Management**
  - Integrated `InstancePortUpdateService` into dashboard startup retry handling to support dynamic port updates when a server needs to retry startup on a different port.
- **Updates Configuration**
  - Removed the "automatically install updates" feature; it now strictly performs update checks based on user preferences.

### Removed

- **Deprecated Playit Setup Flow**
  - Removed the obsolete `PlayitSetupWizard` navigation route and wizard pages.
  - Removed unit tests tied to the deprecated wizard route.
- **Discord Commit Notifications**
  - Removed the Discord commit notification workflow.

### Reasoning

This release separates reliability needs by service area and greatly improves the maintainability of the codebase through Clean Architecture. Delaying the Playit setup and adding a password prompt for Remote Control directly address user friction and security. Removing the old Playit setup wizard route keeps navigation cleaner, while the new instance port update service lays groundwork for smoother automatic recovery when ports need to change during server startup retries.

### Upgrade Impact

- **Backups:** Google Drive backup operations should be more resilient when the primary proxy endpoint is unavailable.
- **Telemetry:** Telemetry uses the updated production proxy endpoint with simpler request behavior.
- **Remote Control:** Users enabling Remote Control for the first time will be prompted to set a password.
- **Playit Setup:** The setup is no longer forced on first launch.
- **Server Startup:** Startup retries can now participate in dynamic port updates through the newly registered service.

---

## v1.9.4 - Custom Accent Colors, UI Polish & Web Dashboard Enhancements

### Summary

v1.9.4 introduces custom accent colors, animated navigation indicators, and multiple visual refinements across the application. It brings dark/light mode support to the Remote Control web dashboard, promotes Forge and NeoForge out of Beta, and improves instance import flexibility by supporting JSON comments and trailing commas.

### Diff Basis

The `v1.9.3...v1.9.4` diff contains 27 commits. The largest changes are in the custom accent color support, the animated navigation indicator for the sidebar, remote control web dashboard theme support, and the Forge/NeoForge stabilization.

### Added

- **UI & Personalization**
  - Added support for custom accent colors throughout the app.
  - Added an animated navigation indicator for sidebar lists to improve feedback.
  - Added a new default image wallpaper along with a restore button to easily revert to it.
  - The default accent color has been migrated to green.
- **Remote Control Dashboard**
  - Added theme toggle and support for light/dark mode in the web dashboard.
  - Improved caching by adding cache-control headers to static files and using a local favicon.
- **Discord**
  - Added a confirmation dialog before linking a Discord account.
  - Added Discord role mentions to release notifications in CI.

### Changed

- **Forge & NeoForge Support**
  - Removed the Beta badge from Forge and NeoForge server options as they are now stable.
  - Enabled the Addons panel for NeoForge servers.
- **UX Refinements**
  - Moved the "Auto-Update Addons" toggle directly to the addons toolbar for easier access.
  - Updated the application logo, icons, and branding images across the app, documentation, and web dashboard.
  - Improved the description text for telemetry settings to be more clear.
- **Instance Management**
  - The instance import parser now allows JSON comments and trailing commas for better resilience with manual backups.

### Fixed

- Resolved nested `ScrollViewer` issues in the Tunnel page that caused scrolling glitches.
- Fixed an issue where the second row height in `AppDialogWindow` wasn't sizing correctly.
- Updated the telemetry proxy base URL to point to the correct production endpoint.

### Reasoning

This release focuses on personalization and user experience. Custom accent colors and new navigation animations make the app feel more native and polished. Promoting Forge and NeoForge out of beta recognizes their stability, while the dark mode addition to the remote control dashboard brings it to parity with modern web expectations.

### Upgrade Impact

- **Appearance:** The default accent color will switch to green, but users can now fully customize it in settings.
- **Remote Dashboard:** Users will see a new theme toggle and updated branding on the web interface.

---

## v1.9.3 - Forge & NeoForge Support, Remote Dashboard & Add-on Auto-Updates

### Summary

v1.9.3 introduces first-class support for Forge and NeoForge servers, automatic add-on updates on server start, and significant resilience improvements for server updates through a new temporary directory rollback system. It also strengthens the existing Remote Control dashboard by adding password authentication and encrypted credentials, alongside new telemetry features and desktop shell polish.

### Diff Basis

The `v1.9.2...v1.9.3` diff contains 58 commits. The largest additions involve the new `AddonAutoUpdateService`, `InstanceRollbackService` for update safety, Forge/NeoForge mod compatibility scanning, and the new `RemoteAuthenticationService` for the web dashboard. Several documentation and README assets were also reorganized or updated.

### Added

- **Forge & NeoForge Support**
  - Added Forge and NeoForge as Beta server types during instance creation.
  - Implemented engine compatibility checks for mods based on loader type (Forge vs. NeoForge vs. Fabric).
  - Enhanced mod compatibility visibility in the UI so users know which mods match their server type.
- **Remote Control Authentication**
  - Added password authentication to the existing Remote Control web dashboard.
  - Added secure encrypted password storage for remote control settings.
- **Add-on Auto-Updates**
  - Added an `AddonAutoUpdateService` to optionally update installed add-ons automatically when the server starts.
  - Added state text overrides and compatibility checks to prevent updating incompatible plugins or mods.
- **Desktop & Shell Polish**
  - Added configuration options for startup behavior, power management, and telemetry settings.
  - Added `WindowsCornerService` to bring Windows 11-style rounded corners to Windows 10.
  - Enhanced keyboard navigation and shortcuts across the application.
  - Implemented a telemetry service (with final heartbeat on shutdown) for app diagnostics.

### Changed

- **Server Updates & Rollbacks**
  - Improved the instance rollback process to use a temporary directory, making server restoration much safer and fixing directory lock issues during updates.
  - Enhanced installer logging and progress reporting during the server setup process.
- **Add-on Management**
  - Integrated auto-update add-ons functionality directly into the Dashboard and UI.
  - Removed the legacy Poggit service.
  - Implemented Geyser detection natively into the codebase and refactored related references.
- **Documentation & UI**
  - Reorganized `docs/assets/` into structured `branding/`, `icons/`, and `screenshots/` directories.
  - Updated README with visual server software icons, gifs, and additional feature screenshots.

### Fixed

- Unwanted mod type badges no longer appear for Paper plugins.
- Guaranteed application shutdown when the main window closes.
- Restrict whitelist commands to only execute when the server is fully online.
- Console and dashboard agent connection checks now correctly include the 'Connecting' state.

### Reasoning

This release focuses on automation and reliability. Forge and NeoForge support opens up a major segment of modded Minecraft. Adding update rollbacks and add-on auto-updates means server operators spend less time doing manual file management and are protected if a major version upgrade fails mid-installation. Finally, adding password authentication to the Remote Dashboard ensures secure access when exposed via public tunnels.

### Upgrade Impact

- **Remote Control:** Users can now set up passwords to secure their remote control web dashboard access.
- **Add-ons:** Servers configured for auto-updates will safely scan and update their add-ons on launch.
- **Telemetry:** A new telemetry service is active but controllable via the App Settings page.

---

## v1.9.2 - Notifications, Discord Linking, Playit Setup & Scroll Reliability

### Summary

v1.9.2 is a focused polish and reliability release. It adds configurable desktop notifications, completes more of the Discord linking loop, simplifies Playit setup, improves Remote Control settings organization, fixes Java instance exports, and centralizes page scrolling so affected pages no longer need App Settings to be visited first.

### Diff Basis

The `v1.9.1...v1.9.2` diff contains 12 commits touching 36 files. The largest changes are in App Settings notification controls, Windows toast activation, Remote Control settings, Playit setup wizard flow, shared WPF scroll handling, instance export contents, and release notification CI.

### Added

- **Configurable Desktop Notifications**
  - Added App Settings toggles for server online notifications, Playit agent connection notifications, Remote Control availability notifications, and AI summary notifications.
  - Shows a Windows toast when a server reaches the online state, including the server name, loader type, and Minecraft version.
  - Shows a Remote Control toast when the web panel is started and a public tunnel URL is available, with duplicate notifications suppressed for the same tunnel URL.
  - Added AI summary completion toasts with a **View** action.
- **AI Summary Toast Navigation**
  - Clicking an AI summary toast now opens PocketMC, restores the main window if needed, navigates to the relevant server settings page, selects the summaries tab, and opens the latest summary automatically.
- **Discord Linking**
  - After a successful `pocketmc://` Discord link activation, PocketMC now calls the configured Discord API `assign-role` endpoint so linked users can receive their Discord role automatically.
- **Remote Control Settings**
  - Split Remote Control permissions and Discord Direct Message notification settings into their own expandable sections for easier scanning.
  - Added a clearer Discord notification section with linked/not-linked state, join server action, and DM notification toggle.

### Changed

- **Playit Setup Wizard**
  - Simplified Playit setup from four steps to two steps: get the setup code, then paste and connect.
  - Consolidated the browser-side Playit instructions into a single checklist so users do not have to click through multiple internal steps.
- **Navigation & Settings Organization**
  - Reordered the footer navigation so Settings appears before Java Setup.
  - Reordered App Settings so behavior, updates, appearance, notifications, Discord, cloud backups, API configuration, AI, and diagnostics are grouped more naturally.
- **Scroll Handling**
  - Centralized mouse-wheel forwarding in `ScrollViewerHelper` with detachable preview handlers and better child-control handling.
  - Applied the shared scroll behavior to Dashboard, Tunnel list, Ports Map, Remote Control, Java Setup, App Settings, and About.
  - The app now disables the shell-owned navigation scroll host for affected pages directly instead of relying on App Settings to initialize that state incidentally.

### Fixed

- **Java Instance Export Completeness:** Java exports now include `eula.txt` alongside server properties, whitelist, ops, bans, and other root files.
- **AI Provider Settings:** Switching AI providers no longer saves the previous provider's endpoint URL under the newly selected provider.
- **Toast Activation:** Windows toast arguments are parsed more safely for summary navigation.
- **Release CI:** Discord release notifications now pass generated release notes through an environment variable, avoiding PowerShell parsing issues with multiline or special-character changelog text.

### Reasoning

This release removes several small but sharp bits of friction. Users get clearer feedback when servers, tunnels, and summaries are ready; Discord linking now completes the role assignment handoff; Playit setup has fewer steps; and page scrolling is initialized at the shell/page level instead of depending on a side effect from App Settings. The export fix also matters for portability because `eula.txt` is part of a complete Java server instance.

### Upgrade Impact

- Notification settings default to enabled, so users may see new desktop toasts after upgrading. They can disable each category from App Settings.
- Discord-linked users may now trigger an `assign-role` call against the configured Discord API.
- Java instance exports now carry `eula.txt`; restored or shared exports should more closely match the original instance.
- No server data migration is required.

---

## v1.9.1 - Discord Integration, QR Codes & Single-Instance Enforcement

### Summary

v1.9.1 improves the Remote Control experience by adding Discord bot integration for automated public tunnel DMs, QR code generation for quick mobile pairing, and structural desktop improvements like single-instance enforcement and deep-link routing.

### Added

- **Discord Integration & Deep Linking**
  - Registered the `pocketmc://` custom URI protocol in the Windows registry to support external application deep links.
  - Implemented automatic Discord account linking when clicking the connection link from the PocketMC Discord Welcome Bot.
  - Added a **Discord Integration** section to the Remote Control page, tracking the linkage status and allowing users to toggle automated public tunnel Direct Messages.
  - Automatically dispatches a webhook to the PocketMC Discord Bot when a public tunnel initializes, sending the remote control URL straight to the user's DMs.
- **Remote Control QR Codes**
  - Added QR code generation for both Local and Public remote control URLs, letting users effortlessly scan to open the dashboard on their mobile devices without typing out complex addresses.
- **Desktop Architecture**
  - **Single Instance Enforcement:** Launching the app multiple times now forces the existing running instance to the foreground instead of silently spawning a duplicate background process.
  - Incoming custom URIs are now passed gracefully from the second process to the primary running process via Named Pipes.

### Fixed

- **Clipboard Reliability:** Refactored copy-to-clipboard actions (like copying URLs or ports) to use a new asynchronous `ClipboardHelper`. This includes built-in retries and COM exception swallowing, preventing crashes when other background apps temporarily lock the Windows clipboard (e.g., `CLIPBRD_E_CANT_OPEN`).
- Replaced the plaintext Discord invite hyperlink with a properly styled Discord-branded "Join Discord Server" button.

### Reasoning

These additions directly attack friction. Typing long URLs on mobile keyboards is awful, which QR codes solve instantly. Finding the app when you've already launched it or accidentally opening multiple instances is annoying, which single-instance locking fixes. And finally, sending the public remote control URL straight to the user's Discord DMs via the Welcome Bot completely closes the loop on making PocketMC a hands-free, remote-first server environment.

### Upgrade Impact

- Upgrading will register the `pocketmc://` protocol handler in the Windows registry.
- Users who attempt to run the app multiple times will now simply have their original window brought into focus.

---

## v1.9.0 - Remote Control Web Dashboard, Instance Import/Export & Security Hardening

### Summary

v1.9.0 is a major feature and security release bringing a full Remote Control web dashboard, Instance Import/Export capabilities, decoupled player management, manual add-on updates, power management features, and Phase 1 security hardening.

### Changed

- **Remote Control & Dashboard**
  - Comprehensive Remote Control web dashboard to manage server instances remotely via a mobile-friendly web UI.
  - Integrated PlayIt HTTPS tunnel provider to securely expose the remote dashboard effortlessly.
  - Remote control pairing authorization, token lifetime configuration, LAN bypass, and active session visibility options.
- **Instance Management**
  - Complete Instance Import and Export functionality with cancellation support and simplified add-on packaging.
- **Player & Whitelist Management**
  - Decoupled player management from the server process.
  - Live server controls with enhanced internal whitelist and Bedrock allowlist support.
- **Add-on & Mod Management**
  - Added an add-on inventory model for classifying installed mods/plugins/packs by kind, state, and filename policy.
  - Added add-on toggle support (enable/disable without deleting files manually).
  - Added add-on update-check models and manual add-on update installation support.
  - Polymorphic add-on metadata scanning across different Mod Loaders.
  - Refactored `SettingsAddonsVM` to cleanly separate file scanning, UI presentation, and state mutation.
- **Core App & Settings**
  - Added power management sleep prevention to natively keep the system awake automatically when a server is running.
  - Added a `ServerRuntimeSettingApplier` path for safer server configuration application.

### Fixed

- **Phase 1 Security Hardening:** Pinned Playit agent checksum, validated Bedrock world paths for backup restore, and applied atomic write safety to downloads and session locks.
- **Google Drive Backups:** Properly escaped literal paths for Google Drive queries to prevent query parsing faults.
- **Process Stability:** Made server process registration atomic and fixed issues where active session locks and log streams could be prematurely deleted.
- **PlayIt Integration:** Refined the Simple Voice Chat proxy prompt message, added async stop support, and ensured predictable agent binary deletion behaviors.
- **UI Adjustments:** Ensured clear state representation when remote control is disabled or when a tunnel is initializing. Modpack overrides correctly persist metadata.

### Reasoning

The introduction of the Remote Control Dashboard transitions the application from a localized manager to a fully accessible host environment, meaning administrators can finally control server instances on the go via a browser or mobile device securely. The Phase 1 hardening efforts drastically improve the application's ability to safely download unverified payloads (PlayIt agents, add-ons), prevent race conditions on session locks, and sanitize configuration updates. Finally, the add-on component refactor creates cleaner ownership and prepares for more robust updates down the line.

### Upgrade Impact

- **Remote Control defaults to Off:** Users must explicitly start remote control sessions and configure access tokens if they wish to manage the application remotely.
- **Add-On State Management:** Add-ons toggled off now retain local configurations but stay safely excluded from the server runtime.
- **Power Management:** System will no longer sleep natively if a PocketMC instance is actively started, overriding standard Windows idle rules for the lifetime of the process.
- **Backups & Security Checks:** Custom manual backup restorations heavily rely on improved Bedrock world path checks, rejecting invalid payload archives for live servers.

---

## v1.8.0 - Instance Version Updates, Persistent Console History & Desktop Operations

### Summary

v1.8.0 is a major operational reliability release. It adds a real update pipeline for existing server instances, persistent current/last console logs, richer add-on metadata, safer marketplace installs, per-instance backup destinations, Windows startup/tray controls, per-server app-launch auto-start, Discord Rich Presence, and an Interactive Ports Map.

### Diff Basis

The `v1.7.7...v1.8.0` diff contains 24 commits and a wide set of changes across updates, marketplace, console, backups, networking, desktop startup, tests, and UI. The largest new areas are the `Features/Instances/Updates` subsystem, `ConsoleLogHistoryService`, `DiscordRpcService`, marketplace file/install hardening, Java mod metadata scanning, and `PortsMapPage`.

### Added

- Version & Updates workflow for stopped server instances.
- Update planning with target version selection, Java runtime requirements, compatible/incompatible add-on reporting, warnings, backups, snapshots, staging, journals, locks, and rollback support.
- Staged update application for server artifacts and marketplace add-ons.
- Add-on migration planning, staging, and application for tracked marketplace add-ons.
- Persistent console history using current, last-session, archive, and legacy fallback log files.
- Read-only last-session console mode for stopped/crashed servers or app restarts.
- Windows startup, start minimized to tray, minimize to tray on close, and per-instance auto-start settings.
- Discord Rich Presence with active server state, version/type, player count, uptime, and join/download action.
- Interactive Ports Map showing instance ports, Playit tunnel addresses, role/status metadata, and edit/copy/navigation actions.
- Per-instance custom local backup directory support.
- Add-on search, sorting, icons, metadata scanning, side-support badges, and warning-first filtering.
- Java mod/plugin metadata scanning for Fabric, Quilt, Forge, NeoForge, legacy Forge, and Bukkit/Paper plugin metadata.
- Marketplace install risk warnings and safer modpack override inspection.

### Fixed

- Console pages can now open for stopped or historical instances after app restart.
- Previous console session logs are no longer overwritten before users can view them.
- Large console logs now load as tails instead of freezing the UI by reading entire files.
- Dependency resolution no longer continues after required dependency failures.
- Marketplace install/update paths now validate staged files, expected extensions, filenames, hashes, and contained paths.
- Bedrock add-on manifest parsing handles string and array versions.
- Bedrock add-on installs now fail properly when no valid manifest is installed.
- Unsafe modpack overrides are blocked from escaping the instance folder or touching protected files.
- Custom backup directories are now included in integrity checks and manifest cleanup.
- Simple Voice Chat detection now requires an actual mod/plugin JAR instead of trusting stale configs/logs.
- Missing bundled Java runtimes now require user confirmation before download/repair.
- Tray-close behavior still performs graceful shutdown when exiting.
- Windows startup minimized launches intentionally skip Minecraft server auto-start.

### Reasoning

The app moved from “create and run servers” toward “operate servers safely over time.” Existing server updates, persistent logs, rollback, and backup-aware changes are the difference between a toy launcher and a tool people can trust with worlds they actually care about. Marketplace hardening also matters because add-on downloads touch executable code and archive extraction, which are exactly where bad assumptions go to become security incidents.

### Upgrade Impact

- Existing `logs/pocketmc-session.log` remains supported as a fallback.
- Version updates should be run on stopped servers.
- Manual/untracked add-ons are preserved but may not update automatically.
- Bedrock packs are preserved during updates, but automatic Bedrock add-on update migration is not supported.
- Windows startup and tray settings default to off.
- Discord Rich Presence is controlled by App Settings.
- Background Java setup defaults to Java 25; older Java versions are prompted on demand.

---

## v1.7.7 - Custom AI Providers, Creator Wizard Improvements & Paper API v3

### Summary

v1.7.7 improves AI configuration, reduces console summary token waste, modernizes the new instance wizard, adds inline world import and gameplay presets, migrates Paper downloads to the PaperMC v3 API, and polishes dashboard metadata.

### Diff Basis

The `v1.7.6...v1.7.7` diff contains 10 commits. The most visible code changes are in the new instance page, AI client/preprocessor, Paper provider, dashboard card view model, and console history loading.

### Changed

- Added Ollama/local-cloud model support and custom endpoint/model overrides across AI providers.
- Hid the endpoint URL input unless it is relevant to the selected provider.
- Added consecutive log-line deduplication before AI processing.
- Suppressed repeated player-list command spam when loading historical console logs.
- Added level seed, world type, gamemode, difficulty, player limit, and custom world import options during instance creation.
- Refactored the creation wizard into a cleaner two-column layout with responsive collapse and a pinned footer action bar.
- Migrated Paper provider resolution to the PaperMC v3 API.
- Improved dashboard “Last Played” display with relative times and exact tooltips.
- Consolidated card metadata to reduce duplicate RAM/slot display clutter.

### Fixed

- Fault Tolerance card alignment in settings.
- Test flakiness around file locks and time-dependent assertions.

### Reasoning

The AI work reduces wasted tokens and configuration friction. The wizard changes move important server choices earlier, where they belong. The Paper API migration is defensive maintenance: depending on old upstream endpoints is a great way to wake up to broken server creation and a user base holding pitchforks made of bug reports.

### Upgrade Impact

- Users using custom AI endpoints should verify provider/model settings after upgrade.
- Paper server creation should be more resilient against upstream API changes.

---

## v1.7.6 - Appearance Customization, Security Hardening & UI Polish

### Summary

v1.7.6 adds custom wallpaper background support, improves About page visuals, and performs a broad security and robustness hardening pass.

### Diff Basis

The `v1.7.5...v1.7.6` diff contains 19 commits. Most changes are security/test-focused, with major work in path validation, settings writes, markdown rendering, DPAPI/process handling, Bedrock add-on safety, and About/appearance UI.

### Added

- Custom background image support for the Wallpaper Blur theme.
- Browse, clear, use-wallpaper fallback, and preview controls for custom backgrounds.
- High-resolution About page logo while preserving the small Minecraft-compatible logo asset.
- Support/donation card and About page scroll fixes.
- Native markdown viewer and emoji formatting improvements for AI summaries.
- Additional security tests for paths, regex timeouts, DPAPI, Bedrock add-ons, settings, disk writes, process/job objects, RCON, and loopback handling.

### Fixed and Hardened

- Directory traversal protections across backup, summary, cloud, add-on, and extraction paths.
- Atomic config/manifest writes to reduce corruption risk during shutdown or power loss.
- Regex operations now use timeouts to reduce ReDoS risk.
- DPAPI credential path handling is stricter.
- UWP loopback checks avoid sync-context deadlocks.
- Java runtime validation and process cleanup paths are more robust.
- Bedrock add-on installer now rejects unsafe or malformed archive paths more consistently.
- AI summary formatting handles markdown and emoji output more reliably.

### Reasoning

This release was about making the app less trusting. That is good engineering. A local server manager downloads files, extracts archives, stores credentials, edits configs, and launches processes. Every one of those verbs is a tiny invitation for chaos if guardrails are weak.

### Upgrade Impact

- Custom background images should be treated as UI preferences only, not core runtime state.
- Security changes may reject paths or add-ons that previously worked only because validation was too permissive.

---

## v1.7.5 - Playit Agent Safety & Java Provisioning Tweaks

### Summary

v1.7.5 hardens Playit agent controls and improves Java runtime ordering and cache correctness.

### Changed

- Added a confirmation dialog before disconnecting the Playit agent, since that action wipes the local secret key.
- Added a Delete Agent action for removing the local `playit.exe`, only enabled when the agent is stopped.
- Removed Simple Voice Chat tunnel IP display from dashboard cards to reduce confusion.
- Fixed dashboard skeleton loaders disappearing before Bedrock/Playit addresses fully resolve.
- Changed Java provisioning order to prioritize Java 25 first, then older versions.
- Updated Java Setup ordering to show newer runtimes first.

### Fixed

- Manually deleted Java runtimes no longer appear as installed after tab switching or refresh.
- Duplicate Java Setup download icon issue.

### Reasoning

This release reduces accidental destructive actions and fixes runtime state lying to the user. “Installed” should mean installed, not “we remembered it fondly from before deletion.”

### Upgrade Impact

- Java runtime state is more filesystem-backed and less cache-trusting.
- Users who intentionally deleted runtimes should see more accurate status.

---

## v1.7.4 - System-Wide Backdrops, Wallpaper Blur & Startup Safeguards

### Summary

v1.7.4 introduces the unified window backdrop system, Wallpaper Blur, improved Acrylic behavior, dynamic light theme support, and safer server startup state handling.

### Changed

- Added Wallpaper Blur theme for Windows 10 and Windows 11 using pre-rendered blurred wallpaper.
- Unified Mica, Acrylic, Wallpaper Blur, Solid Dark, and Solid Light into a single background selector.
- Reworked native Acrylic handling with DWM/PInvoke-backed dark mode attributes.
- Improved unfocused-window behavior so frosted effects remain visually consistent.
- Added dynamic light theme support instead of forcing dark UI everywhere.
- Added `ServerState.SettingUp` to block duplicate startup attempts during preflight work.
- Improved cancel/error handling so aborted preflight flows revert server state correctly.
- Simplified confirmation dialog button layouts.
- Enlarged clickable player metric target on dashboard cards.

### Reasoning

This was half UX polish, half state safety. Visual themes matter because the app is a desktop product, but `SettingUp` matters more: double-click startup races are how users get duplicate processes, broken ports, and bug reports that read like haunted-house transcripts.

### Upgrade Impact

- Theme settings become more explicit.
- Startup flow should be safer during Playit, memory, or Simple Voice Chat preflight prompts.

---

## v1.7.3 - Tunnel Display Fix

### Summary

v1.7.3 fixes Playit tunnel addresses disappearing from server cards even when tunnels are active.

### Fixed

- Tunnel addresses now remain visible while resolving.
- Server cards show pending/error states when tunnels exist but addresses are not allocated yet.
- Playit API parsing supports multiple response shapes.
- Java, Bedrock/Geyser, and Simple Voice Chat tunnel resolution paths have expanded coverage.

### Reasoning

Blank connection cards are not “minimal UI.” They are silent failure wearing a clean shirt. This patch makes tunnel state visible and actionable.

### Upgrade Impact

- Users should see clearer dashboard tunnel state during address allocation or tunnel-limit conditions.

---

## v1.7.2 - Simple Voice Chat Tunneling & Networking Refinements

### Summary

v1.7.2 adds first-class Simple Voice Chat support with automatic detection, configuration tracking, and one-click tunnel provisioning. It also refactors tunnel orchestration for multi-tunnel scenarios.

### Added

- Detection for Simple Voice Chat across mod/plugin JARs, configs, and logs.
- Simple Voice Chat port/config tracking.
- Non-blocking first-run prompt for creating a voice tunnel.
- Dashboard status for voice tunnel health and public address availability.
- Metadata fields for voice config path, port, tunnel ID, address, warning state, and status.
- Tests for detection, parsing, first-run prompts, and tunnel lifecycle behavior.

### Changed

- Refactored `InstanceTunnelOrchestrator` to handle primary server and voice tunnel flows separately.
- Improved Playit API request/response handling and token refresh fallbacks.
- Added richer port binding role classification for diagnostics and preflight checks.
- Improved port conflict detection for auxiliary ports.

### Reasoning

Simple Voice Chat is not just “another port.” It has first-run config timing, UDP behavior, server-mod detection, and tunnel lifecycle problems. Treating it as a real feature instead of a manual footnote makes cross-network voice setups much less miserable.

### Upgrade Impact

- Existing servers with Simple Voice Chat may prompt for tunnel creation.
- Voice chat may still require the mod/plugin to generate config on first launch before final tunnel patching.

---

## v1.7.1 - Backup Intelligence, Health Monitoring & UI Polish

### Summary

v1.7.1 upgrades backups from plain archives into versioned, metadata-rich records with integrity checks, health warnings, and better About page links.

### Added

- Sequential backup version badges.
- Manual/scheduled trigger labels.
- Size delta tracking between backups.
- Backup cards with timestamp, size, server type, and Minecraft version.
- Editable backup labels stored in `backup-manifest.json`.
- SHA-256 integrity verification per backup.
- Disk-space, failed-backup, overdue-schedule, and summary-bar warnings.
- Feedback/bug report card and native GitHub button in the About page.

### Fixed

- Server icon caching issue that caused custom icons to revert visually after settings reload.

### Reasoning

Backups only matter if users can trust, identify, and restore the right one. Metadata, checksums, labels, and health warnings turn backups into operational history instead of a folder full of mystery ZIPs.

### Upgrade Impact

- Backup manifests become more important for display and integrity features.
- Existing backups without metadata may show less historical detail than new backups.

---

## v1.7.0 - Robust Cloud Backups, Secure OAuth Proxy & One-Click Restore

### Summary

v1.7.0 adds native cloud backup and restore support for Google Drive, Dropbox, and OneDrive using a hybrid OAuth architecture.

### Added

- One-click cloud restore for remote backups.
- Restore write-safety guards that disable restore while servers are running.
- Direct provider integrations for Dropbox, Google Drive, and OneDrive.
- DPAPI encryption for stored cloud access and refresh tokens.
- Google OAuth helper proxy for secure token exchange without exposing client secrets in the open-source app.
- PKCE public-client flows for Dropbox and OneDrive.
- Verbose OAuth/provider diagnostic handling.
- Cloud backup documentation and Playit tunnel integration documentation.

### Reasoning

Cloud backups are high-value, but OAuth secrets in an open-source desktop client are a trap with neon lights. The hybrid proxy approach keeps Google secrets out of the repo while letting Dropbox/OneDrive use public-client flows properly.

### Upgrade Impact

- Users must authenticate providers before cloud backup/restore.
- Restore is intentionally blocked for running servers to prevent world corruption.
- Developer setup requires correct OAuth/proxy configuration.

---

## v1.6.9 - Playit.gg Connectivity & Versioning Resilience

### Summary

v1.6.9 fixes Playit agent provisioning failures by pinning a stable signed agent and correcting version fallback behavior.

### Fixed

- Pinned Playit agent downloads to signed `v0.17.1` instead of floating latest.
- Fixed fallback behavior where missing executable version metadata could incorrectly use the PocketMC app version.
- Deprecated local `playit.exe` files are refreshed on upgrade.

### Reasoning

Network integration cannot depend on whatever upstream labels “latest” today. Pinning a known-good agent reduces random breakage from upstream release churn, humanity’s favorite way to outsource chaos.

### Upgrade Impact

- Existing Playit agent binaries may be replaced automatically.
- Playit registration should avoid `AgentVariantVersionNotFound` caused by incorrect version fallback.

---

## v1.6.8 - Server Settings, Player Management & Dashboard Polish

### Summary

v1.6.8 expands server settings with render/simulation distance controls, redesigns Player Management, and improves dashboard loading indicators.

### Added

- Render and simulation distance sliders for Java, Bedrock, and PocketMine engines.
- Player Management sidebar navigation.
- OP status ToggleSwitch with live updates.
- Engine-aware dashboard skeleton loading rows.

### Fixed

- OP status binding bug caused by switching to non-ListView containers.
- Geyser IP rows no longer show before addresses resolve.
- Remaining build warnings were cleaned up.
- Test suite updated for slider behavior.

### Reasoning

This release improves day-to-day administration. Settings should map to the server engine users actually run, and dashboard loading states should not imply nonexistent addresses.

### Upgrade Impact

- Player management UI behavior changes visually but keeps the same administrative goal.
- Engine-specific settings are more accurate.

---

## v1.6.7 - AI Intelligence Fixes & Marketplace Upgrades

### Summary

v1.6.7 fixes AI summary timing, improves markdown rendering, and adds installed add-on update workflows.

### Added

- Installed add-on update checks.
- Individual update and Update All actions for marketplace add-ons.
- Rich markdown rendering for AI summaries.
- “Total Online Time” header in summaries.

### Fixed

- Session duration timezone bug that produced hardcoded offset-like values.
- AI summary rendering for emojis, soft line breaks, and list formatting.
- Add-on reinstall dialog preselection.
- Removed legacy modpack ZIP UI from the new instance wizard.

### Reasoning

AI summaries are only useful if the time math is not nonsense. Add-on update support also reduces maintenance friction for servers that rely on marketplace-installed content.

### Upgrade Impact

- Older corrupted summary durations may be recalculated.
- Add-on updates still depend on provider metadata quality and loader/version compatibility.

---

## v1.6.6 - Server Settings Polish & Bedrock Integration

### Summary

v1.6.6 improves server settings behavior for Bedrock and PocketMine and removes Java-centric UI assumptions from non-Java engines.

### Added

- Vanilla add-ons empty state explaining that Vanilla servers do not support mods/plugins.
- Player Management refresh now reloads live OP status and gamemodes.
- Dedicated Bedrock/PocketMine MOTD/server-name workflow.

### Fixed

- Bedrock/PocketMine world imports support `.mcworld` and ZIP archives more reliably.
- PocketMine Addons tab correctly enables marketplace/local file behavior.
- Gameplay Rules separator rendering issue.
- Test regressions from Java player-name quoting changes.

### Reasoning

The app supports more than Java now, so Java-only assumptions in settings become bugs. This release tightens engine-aware UX instead of making Bedrock users navigate Java-shaped nonsense.

### Upgrade Impact

- Bedrock/PocketMine settings should show fewer irrelevant Java-only controls.
- World import behavior is more engine-specific.

---

## v1.6.5 - Cross-Play & PocketMine Player Management Fixes

### Summary

v1.6.5 fixes ban/op handling for Floodgate players and PocketMine banned-player parsing.

### Fixed

- Java servers now format Floodgate Bedrock player names correctly for ban/op commands.
- PocketMine `banned-players.txt` pipe-delimited format is parsed correctly.
- PocketMine unban operations now work from the UI.

### Reasoning

Cross-play administration fails fast when player names are formatted incorrectly. This patch fixes real admin commands, not decorative UI dust.

### Upgrade Impact

- Cross-play player moderation should be more reliable after upgrade.
- PocketMine ban lists should display accurately.

---

## v1.6.4 - Player Management, Console Intelligence & Bedrock Profiles

### Summary

v1.6.4 adds the first major Player Management suite, console log classification/filtering, and engine-aware settings profiles.

### Added

- Player Management UI for operators, banned players, banned IPs, and whitelists.
- State-file-backed player administration services.
- Console log classification and severity/origin filtering.
- Engine-aware settings profiles.
- Native Bedrock settings for Bedrock-specific properties.

### Fixed and Improved

- Backup service dynamically resolves Bedrock/PocketMine world folders instead of assuming `world/`.
- Production release-note extraction in CI was improved.
- Legacy tunnel limit dialog classes and redundant settings dependencies were cleaned up.

### Reasoning

This is where PocketMC becomes more server-admin tool than launcher. Player controls, logs, and engine-aware settings are core operational features.

### Upgrade Impact

- Settings and backup behavior become more engine-specific.
- Existing Bedrock/PocketMine instances benefit from more accurate world targeting.

---

## v1.6.3 - Installation Lifecycle & UI Safety

### Summary

v1.6.3 adds cancellation, safety locks, and better install state tracking for server software downloads and setup flows.

### Added

- Safe cancellation for server downloads with cleanup of partial files and pending folders.
- Sidebar navigation lock during downloads.
- Close confirmation during active downloads.
- Explicit `Installing` status for installer-processing states.
- Java runtime download progress dialog.
- Runtime provisioning gate.
- More resilient tunnel polling.

### Fixed

- Console anti-freeze output throttling for high-volume logs.
- First-time Playit dashboard connection flow redirects correctly.
- Bedrock backups dynamically resolve the configured world folder.
- Floodgate installs for Paper/Spigot use official GeyserMC API routing.
- Tunnel page scrollbar polish.

### Reasoning

Install flows are vulnerable to half-finished state. Cancel buttons, locks, and explicit statuses stop the app from pretending a server exists before the files and setup actually make sense.

### Upgrade Impact

- Interrupted installs should clean up more reliably.
- Users should see clearer progress when runtime downloads are required.

---

## v1.6.2 - LAN Connectivity & Resilient Tunneling

### Summary

v1.6.2 adds LAN address visibility and improves Playit tunnel creation failure handling.

### Added

- LAN IP and port display on instance cards.
- Copy button for LAN addresses.
- Better port metadata persistence for offline display.
- API-driven Playit tunnel limit handling.
- Persistent manual tunnel creation dialog after failures.
- Non-blocking auto-provisioning failure notifications.

### Reasoning

Not every server connection needs a public tunnel. Showing LAN addresses helps local play immediately, while better tunnel-limit handling turns vague failure into something users can act on.

### Upgrade Impact

- Dashboard cards now show local and public connection paths more clearly.
- Tunnel-limit failures should be less cryptic.

---

## v1.6.1 - Cross-Play & UI Tweaks

### Summary

v1.6.1 fixes cross-play config patching and improves Bedrock dashboard presentation.

### Fixed

- Geyser config port patching for Fabric, Forge, and NeoForge by searching the correct `config/` path.
- Cross-play Bedrock hostname copy button no longer copies numeric IP by mistake.
- Dedicated Bedrock cards use a more appropriate icon.

### Reasoning

Small patch, real pain removed. Copy buttons should copy what they say, which is apparently a bar modern software still trips over.

### Upgrade Impact

- Cross-play connection info should be more accurate.
- Non-Spigot Geyser port patching should behave correctly.

---

## v1.6.0 - Dynamic Theming & Advanced Tunnel Management

### Summary

v1.6.0 adds user-selectable themes and replaces manual tunnel guidance with automated Playit tunnel management.

### Added

- Light, Dark, and System theme selection.
- Dynamic resources for readable dashboard/tunnel UI across themes.
- Automated tunnel provisioning on server start.
- Tunnel rename, local port edit, enable/disable, and delete controls.
- Explicit Save states for tunnel edits.
- Skeleton loading and clearer error states during tunnel resolution.

### Reasoning

This release removes manual tunnel setup friction. Users want to run a server, not perform a small networking ritual under fluorescent lighting.

### Upgrade Impact

- Tunnel management becomes app-driven instead of guide-driven.
- Theme preference becomes configurable.

---

## v1.5.4 - Playit.gg Connection Gate & Settings Refactor

### Summary

v1.5.4 adds a pre-start Playit agent warning gate and cleans up server settings.

### Added

- Pre-start warning dialog when the Playit agent is disconnected or awaiting setup.
- Centralized agent/tunnel state using `AgentProvisioningService`.
- Better handling for pending states such as `AwaitingSetupCode`.
- Network reliability test helper.
- Additional server launch configurator tests.

### Removed

- Legacy Software Updates expander from Server Settings.

### Reasoning

Starting a server while the tunnel agent is clearly not ready creates avoidable confusion. This release makes connection readiness visible before startup instead of after users wonder why nobody can join.

### Upgrade Impact

- Server startup may show a warning if Playit is disconnected or not linked.

---

## v1.5.3 - Java Management, Networking & Setup Fixes

### Summary

v1.5.3 improves Playit setup UX, Java runtime lifecycle controls, and port conflict messaging.

### Added

- Four-step Playit setup wizard.
- Per-runtime Download controls for missing Java versions.
- User-removed Java runtime intent tracking.
- Protection against deleting Java runtimes used by running servers.
- Atomic deletion state handling with rollback on filesystem failure.

### Fixed

- Offline servers no longer permanently reserve ports.
- Port conflict dialogs better identify external processes and likely fixes.
- Removed legacy Secret Key and Provisioning Backend fields.

### Reasoning

This release respects user intent around Java runtimes and makes setup less error-prone. If users delete a runtime, the app should not immediately resurrect it like a cursed folder.

### Upgrade Impact

- Java provisioning becomes more selective.
- Playit setup becomes guided and safer.

---

## v1.5.2 - Intelligence Safeguards & Under-the-Hood Fixes

### Summary

v1.5.2 adds AI summary cost safeguards, improves summarization prompts, fixes Bedrock IPv6 port conflicts, and simplifies console UI.

### Added

- Large-log warning before AI summarization for sessions above roughly 1.5 MB.
- Improved summarization prompt that ignores PII and focuses on performance/configuration issues.

### Fixed

- Bedrock IPv6 port is assigned from IPv4 port + 1 to avoid multi-instance conflicts.
- Removed command suggestion overlay from the console to reduce accidental commands and heavy parsing.

### Reasoning

AI features should not surprise users with cost or privacy risk. Console suggestions were also doing too much for too little benefit.

### Upgrade Impact

- Users may see warnings before summarizing large sessions.
- Bedrock multi-instance port behavior should be safer.

---

## v1.5.1 - Setup UX Fixes & Active Server Indicators

### Summary

v1.5.1 improves first-time setup and dashboard visibility.

### Fixed and Improved

- Default setup directory is created automatically if missing.
- Continue button can be enabled for the default directory.
- Running server cards receive an emerald highlight border.

### Reasoning

First-run setup should not fail because the default folder does not exist yet. That is the software equivalent of forgetting to open the door after inviting someone in.

### Upgrade Impact

- First-time users should have a smoother setup path.
- Running instances are easier to spot.

---

## v1.5.0 - Modloader Expansion, Marketplace Intelligence & Instance Management

### Summary

v1.5.0 adds NeoForge support, loader-aware marketplace filtering, dependency resolution, instance renaming, and stronger release/documentation infrastructure.

### Added

- NeoForge server creation support.
- Loader-aware Modrinth and CurseForge search filtering.
- `EngineCompatibility` model for marketplace compatibility.
- Dependency resolver and add-on manifest tracking.
- Instance renaming with collision detection and case-safe directory moves.
- Instance name and description editing.
- Minimum version filtering in providers.
- Issue templates, contributing docs, license, funding link, and CI release publishing improvements.

### Fixed

- Modrinth relaxed fallback no longer returns arbitrary incompatible loaders.
- Spurious incompatible-loader warnings reduced.
- Multi-monitor window persistence task removed due to layout issues.
- `.devin` directory removed.

### Reasoning

This release formalizes compatibility. Marketplace installs without loader/version checks are just random JAR roulette with extra steps.

### Upgrade Impact

- Marketplace results should be more relevant.
- Instance directory changes are safer, but renaming still needs filesystem permissions.

---

## v1.4.3 - Port Engine, Cross-Play & UI Enhancements

### Summary

v1.4.3 introduces a port reliability engine, configurable Geyser Bedrock ports, dashboard UI modernization, and release workflow improvements.

### Added

- Port reliability engine with tests.
- Configurable per-instance Geyser Bedrock UDP ports.
- Numeric IP display alongside hostnames.
- Separate copy buttons for precise address copying.
- Automatic Geyser config patching.
- Fabric API auto-download during Geyser setup for Fabric servers.
- Modern dashboard grid layout and enhanced connection blocks.

### Fixed

- Duplicate config-level ports no longer block startup unless another instance is actually running.
- Session log handle leaks after server exit.
- Clipboard crashes during IP copy.
- Build locking during publishing.
- XAML symbol rendering crashes.
- Console scrolling behavior.

### Reasoning

The networking model needed to become explicit. Multiple instances, cross-play, Geyser, and tunnels cannot be managed reliably with “hope port 25565 is free.”

### Upgrade Impact

- Users running multiple cross-play servers should see fewer port collisions.
- Dashboard connection information becomes more detailed.

---

## v1.4.2 - UI Modernization & Observatory Hardening

### Summary

v1.4.2 improves AI summary presentation, console filtering/search, command history, and Geyser/Floodgate provisioning.

### Added

- Emerald-themed AI Summary panel.
- `Markdig.Wpf` markdown rendering.
- Severity filters for console logs.
- Regex console search.
- Command history navigation and command suggestions.
- CI/CD workflow hardening.
- Single-source versioning sync across project files, changelog, and CI.

### Fixed

- Geyser/Floodgate provisioning migrated to Modrinth builds to resolve Fabric download failures.
- Partial plugin download cleanup and retry behavior improved.

### Reasoning

This release improves observability. Servers fail in noisy ways, so log filtering, regex search, and readable summaries help users find the actual problem instead of drowning in console soup.

### Upgrade Impact

- AI and console UI should be easier to scan.
- Cross-play setup should be more reliable for Fabric servers.

---

## v1.4.0 - Bedrock & PocketMine Protocol Expansion

### Summary

v1.4.0 expands PocketMC from Java-only management into multi-protocol hosting with native Bedrock Dedicated Server and PocketMine-MP support.

### Added

- Bedrock Dedicated Server version discovery via community manifest.
- One-click BDS installation.
- Bedrock `.mcpack` and `.mcaddon` import support.
- Automatic `world_behavior_packs.json` and `world_resource_packs.json` updates.
- UWP loopback helper for Minecraft for Windows local connections.
- PocketMine-MP support with app-managed PHP runtime.
- Poggit marketplace support for PocketMine plugins.
- PocketMine generator sanity patching.
- Engine-aware Addons tab filtering.
- Native Bedrock/PocketMine dashboard adjustments.

### Fixed

- BDS provisioning now uses safe temp paths to reduce access-denied failures.
- Native Bedrock duplicate Bedrock IP row is suppressed.

### Reasoning

This is a milestone release because it changes the product boundary. PocketMC stops being only a Java server helper and becomes a local-first Minecraft server manager across Java, Bedrock, and PocketMine.

### Upgrade Impact

- Users can create native Bedrock and PocketMine servers.
- Bedrock local connections may require UWP loopback exemption.

---

## v1.3.0 - Architectural Hardening & Observability

### Summary

v1.3.0 is an architecture and reliability hardening release. It adds artifact verification, graceful shutdown, PII scrubbing, RCON-based command execution, dependency health monitoring, support bundles, and major modular refactoring.

### Added

- SHA1/SHA256 artifact verification in downloads.
- Graceful app/server lifecycle shutdown via `IApplicationLifecycleService`.
- Extended PII scrubbing for logs before AI summaries.
- Managed RCON client for Java process interaction.
- Dependency health monitor for Adoptium, Playit.gg, and Modrinth.
- Support bundle export with masked sensitive properties.
- External backup replication directory support.
- `IAssetProvider` abstraction.
- Moved resource monitoring into the instance/services architecture.

### Reasoning

This release attacks prototype debt. It adds integrity checks, safer shutdowns, less private log leakage, and better failure diagnostics, which are the boring pieces users only notice when missing.

### Upgrade Impact

- Shutdown behavior becomes more deliberate.
- Diagnostics and support bundles should make bug reports easier to act on.
- Internal structure changes affect maintainers more than users.

---

## v1.2.5 - Health Monitoring, Support Bundles & Lifecycle Safety

### Summary

v1.2.5 adds dependency health checks, external backup replication, support bundle export, RCON support, hash verification, PII redaction, graceful shutdown extraction, and update-check initialization.

### Changed

- Added dependency health monitoring.
- Added external backup replication.
- Added support bundle export.
- Added RCON client, download hash verification, and PII redaction.
- Extracted graceful shutdown into `IApplicationLifecycleService`.
- Moved `ResourceMonitorService` and introduced `IAssetProvider`.
- Initialized update checks on startup.
- Refreshed settings button state and added pack icon support.

### Reasoning

This release laid the foundation for the larger v1.3.0 hardening work. It begins separating operational concerns from UI glue.

### Upgrade Impact

- Diagnostics and update status become more visible.
- Backup replication can be configured separately from local backups.

---

## v1.2.4 - Community, Release & Packaging Guidance

### Summary

v1.2.4 improves community/support links and release packaging documentation.

### Changed

- Added Discord/community support references in the app and README.
- Added release and packaging guidance for Velopack.
- Updated release workflow notes to use `RELEASE_PAT`.

### Reasoning

A project needs a support path and a repeatable release process. Otherwise every release becomes a hand-crafted little disaster.

### Upgrade Impact

- Mainly documentation and release process impact.

---

## v1.2.3 - Velopack Migration

### Summary

v1.2.3 migrates installation and update packaging from Inno Setup to Velopack.

### Added

- Velopack startup bootstrapping before WPF startup.
- Automatic update checks in the shell layer.
- GitHub Actions publishing for `win-x64` output.
- Velopack packing and release asset upload.

### Removed

- Inno Setup installer script.

### Reasoning

Velopack gives the app a cleaner path toward auto-updates and modern Windows distribution. Inno Setup is fine until update UX matters, and then the suffering begins.

### Upgrade Impact

- Packaging and update behavior changes.
- Maintainers should use the Velopack release workflow instead of the removed Inno script.

---

## v1.0.0 - Initial Stable Release

### Summary

v1.0.0 is the initial stable PocketMC Windows desktop release.

### Included

- Core WPF desktop shell.
- Minecraft server instance management.
- Dashboard, console, settings, and backup pages.
- Java setup support.
- Playit.gg tunneling integration.
- Windows notifications and basic app shell behavior.

### Reasoning

This version established the core product loop: create a server, run it locally, manage it from a GUI, and expose it through tunneling without requiring users to live inside a terminal like it is a character-building exercise.

### Upgrade Impact

- Baseline release.
