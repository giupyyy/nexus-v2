# NEXUS

NEXUS is a native Windows 11 desktop app built with **.NET 8 WPF + Microsoft Edge WebView2**, SQLite, and real Windows telemetry APIs. It builds on **GitHub Actions** into a portable, self-contained Windows x64 zip (`NEXUS-win-x64.zip`) — **no dev tools, Python, or Node required on your PC.**

## Features

- **Customization Studio**: 10 curated theme presets (Obsidian Volt, Arctic Frost, Crimson Ops, Nightfall, Emerald Core, Daylight Pro, Solar Flare, Neon Rose, Deep Ocean, Graphite); custom accent, secondary accent, background and card colors; font style (Modern / Tactical / Technical), background pattern (Aurora / Grid / Dots / Stripes / Flat), accent glow toggle, font size, density, corner radius, transparency and animations; background image with dim and blur controls (image is read-only, minimum 25% dim enforced for legibility); **My Saved Themes** to store your own looks on this PC; a live sample preview; Dashboard widgets you can move, resize (half/full width), show or hide; Sidebar reorder, hide and collapse; automatic saving, theme export/import JSON, and reset to default. Text contrast and accent readability are adjusted automatically, and **Settings can never be hidden**.
- **App icon**: custom multi-size NEXUS icon (`Assets/nexus.ico`) for the exe, taskbar, window, title bar and UI favicon.
- **Weekly Goals & Performance Insights widgets**: editable weekly targets (elims, wins, games) with progress bars, plus form trend (last 5 vs previous 5), win rate, average placement and best drop spots computed from your real match stats.
- **Command Palette search & shortcuts**: Ctrl+K searches actions, matches, sessions and tournaments; Alt+1…9 jumps between views; N starts/stops a session; / focuses search; ? shows all shortcuts. Stopping a session respects the confirm setting.
- **Dashboard**: Live PC telemetry sparklines (CPU, RAM, Network, GPU 3D Engine), active session hero card, performance insights, weekly goals, recent matches, recent sessions, tournament snapshot, and optional recent clips — all arranged by your own widget layout.
- **Sessions & Safe Replay Archiver**: Start/stop sessions linked to tournaments. Watches `%LOCALAPPDATA%\FortniteGame\Saved\Demos` **read-only** and copies finished replays into `%LOCALAPPDATA%\NEXUS\Replays\<Session>\` as `Game 1`, `Game 2`, ... with SHA-256 deduplication. Also includes **Scan & Import Existing Replays**.
- **Tournaments & Configurable Scoring**: Create events with presets (`Solo Cash Cup`, `Duo Cup`, `FNCS Finals`, `Custom Blank`) or custom points-per-elimination and cumulative placement thresholds. Automatically computes total points, average points, average placement, and wins from linked matches.
- **Match Library & Analytics**: Searchable/filterable/sortable archive (newest, oldest, best placement, most elims, most damage, most points) with CSV export, full **manual stats editing** (placement, elims, assists, damage dealt/taken, drop spot, tags, VOD notes), and Canvas charts (eliminations per match, tournament points trend, placement distribution).
- **Clips (Optional, Off by Default)**: Hidden from the sidebar and dashboard until you choose a clips folder and enable them in Settings. Indexes `.mp4`, `.mkv`, `.mov`, `.webm` read-only from your chosen folders, plays clips inside NEXUS with HTTP 206 byte-range seeking, suggests match links by timestamp, and supports favorites/tags/notes. **Clip files are never modified or deleted.**
- **Info & Profile**: Editable profile card with your name, tagline, about text, Discord, GitHub and arbitrary extra links. Defaults to `https://discord.gg/y7Up9gkAuK` and `https://github.com/giupyyy`; no invented links. Links open in your default browser.
- **System Monitor**: Live 1 Hz Windows Performance Counter & Win32 memory/network/disk telemetry graphs, hardware specs, and fixed drive usage bars. Reports `N/A` honestly for CPU/GPU temperatures because user-mode Windows APIs do not reliably expose die temperatures without a kernel sensor driver.
- **Settings & Backups**: Native Windows folder/image/file pickers, optional clips folder management, auto-match window, shortcuts to Customization and Info, and one-click SQLite database backup.

> **Removed completely:** OBS integration and the app/game launcher (including all related settings, dependencies, and commands). NEXUS does not launch Fortnite or any external application; it only watches your Demos folder and opens `https://` profile links in your default browser.

## Download & Run (No Dev Tools Needed)

**Fastest option:** this folder contains a finished, self-contained **`NEXUS-win-x64.zip`**. Extract it anywhere on Windows 11 and run **`NEXUS.exe`** — no .NET SDK, Python, Node, or installer required. The only prerequisite is the **Microsoft Edge WebView2 Runtime** (preinstalled on Windows 11; otherwise available from Microsoft).

### Rebuild via GitHub Actions

1. Create a new repository on [GitHub](https://github.com/new) (e.g. `nexus`), or push to your existing `giupyyy/nexus` branch `feat/nexus-command-center`.
2. Upload the contents of this folder to the repository (including the hidden `.github/workflows/build.yml` file!).
   - Tip: If uploading through the browser, verify that `.github/workflows/build.yml` exists in your repo afterwards — GitHub's web uploader sometimes skips dotfiles unless uploaded via GitHub Desktop or the `gh` CLI.
3. Open the **Actions** tab → select **Build NEXUS (Windows x64)** → click **Run workflow** (or push a commit).
4. Scroll down to **Artifacts** and download **`NEXUS-win-x64`**.
5. Extract the zip anywhere and run **`NEXUS.exe`**!
   - To create a permanent GitHub Release download, push a version tag such as `v0.1.0`.

### If GitHub Actions stays "Queued"

A queued job means GitHub could not allocate a hosted runner. This is an account/repository setting, not a code error, and the local `NEXUS-win-x64.zip` above works immediately. To fix Actions:

- **Private repo on GitHub Free with Actions budget exhausted:** Go to **Settings → Billing & plans → Spending limits** and raise the Actions spending limit (or add a payment method), or wait for the monthly reset. Windows runners cost 2x Linux minutes, and `$0` spending limit blocks allocation once included compute is used.
- **Actions disabled:** **Settings → Actions → General** → enable **Allow all actions and reusable workflows** (or allow `actions/checkout`, `actions/setup-dotnet`, `actions/upload-artifact`).
- **Stale queued runs:** cancel old runs in the **Actions** tab first; this workflow uses `concurrency.cancel-in-progress` so new pushes cancel superseded runs automatically.
- **Public repositories** get standard GitHub-hosted Windows runners free and unlimited.

## Safety & Integrity Guarantees

- **Original replays and clips untouched**: NEXUS opens `.replay` files strictly with `FileAccess.Read` and `FileShare.ReadWrite | FileShare.Delete` and only copies them to `%LOCALAPPDATA%\NEXUS\Replays\`. Background images and optional clips are opened read-only. It never modifies, moves, or deletes original replay or clip files.
- **Zero Fortnite / anti-cheat interaction**: NEXUS does not inspect, open handles to, inject into, or read memory from Fortnite or any anti-cheat process, and does not launch any games or apps.
- **No fake data**: Empty states appear when you have no sessions/matches/tournaments/clips yet, and unavailable hardware sensors display `N/A`.
- **Encrypted replays handled honestly**: Modern Fortnite replays encrypt internal match events; NEXUS reads unencrypted outer header metadata (duration, timestamp, changelist, live/compressed/encrypted flags) and lets you enter placement/elims/damage by hand.

## Tech Stack

- Host: `.NET 8.0` WPF (`net8.0-windows`, `win-x64` self-contained)
- UI Shell: `Microsoft.Web.WebView2` (`1.0.4443.33`) with virtual host mapping + custom HTTP 206 local video streaming and read-only background image serving
- Storage: `Microsoft.Data.Sqlite` (`8.0.11`) in WAL mode (`%LOCALAPPDATA%\NEXUS\nexus.db`); customization and profile stored in dedicated DB keys
- Telemetry: Win32 `GlobalMemoryStatusEx`, `PerformanceCounter` (`System.Diagnostics.PerformanceCounter` `8.0.0`), `NetworkInterface`, `DriveInfo`, WMI (`System.Management` `8.0.0`)
- Frontend: Vanilla ES modules, CSS-variable customization engine ("Tactical Obsidian" + 10 presets), inline Lucide-style SVGs, DPR-scaled HTML5 Canvas charts (zero npm/CDN runtime dependencies)
