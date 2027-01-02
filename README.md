# NEXUS

[![Build](https://github.com/giupyyy/nexus-v2/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/giupyyy/nexus-v2/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/giupyyy/nexus-v2?label=release)](https://github.com/giupyyy/nexus-v2/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6)](#requirements)
[![License](https://img.shields.io/github/license/giupyyy/nexus-v2)](LICENSE)
[![Discord](https://img.shields.io/badge/Discord-Join%20the%20community-5865F2?logo=discord&logoColor=white)](https://discord.gg/2AgcfFnRRq)

NEXUS is a Windows desktop multi-game tracker. It records finished matches across Valorant, Counter-Strike 2, League of Legends, Dota 2, PUBG, Rocket League and Fortnite, groups sessions into tournaments and compares your performance. It runs in the background, shows your stats in one clean dashboard, and keeps your data on your own PC.

It is built with **.NET 10**, **WPF + Microsoft Edge WebView2**, **SQLite** and plain JavaScript. You do not need Node.js, Python or any other developer tool to run it.

## Community

Join the Discord server for support, feedback and news: https://discord.gg/2AgcfFnRRq

## Download and install

Get the newest build from the [Releases page](https://github.com/giupyyy/nexus-v2/releases/latest).

| File | What it is |
| --- | --- |
| `NEXUS-Setup-<version>.exe` | Installer. Installs for the current user only (no admin rights needed). Adds NEXUS to the Start Menu and can add a desktop shortcut. Uninstalling keeps your data. |
| `NEXUS-win-x64.zip` | Portable build. Extract it anywhere and run `NEXUS.exe`. |

### Requirements

- Windows 10 or Windows 11 (64-bit).
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). It is preinstalled on Windows 11 and on most Windows 10 PCs.

Released builds are self-contained, so you do not need to install .NET. They are not code-signed, so Windows SmartScreen may show "Windows protected your PC". Choose **More info → Run anyway** to start NEXUS.

## What NEXUS tracks

| Game | Data source | Setup |
| --- | --- | --- |
| Fortnite | Local replay archive. Watches your replay folder (optional) and copies each finished .replay into the active session. | Enable Fortnite in Auto Tracking. Check the replay folder in Settings. |
| Valorant | HenrikDev API (unofficial community API). | Enter your own API key, Riot ID, region and platform. |
| Counter-Strike 2 | Official Game State Integration (local). | NEXUS writes the config file into the game `cfg` folder after you confirm. |
| League of Legends | Official Live Client Data API (local, port 2999). | None. |
| Dota 2 | Official Game State Integration (local). | NEXUS writes the config file after you confirm. |
| PUBG: Battlegrounds | Official PUBG Developer API. | Enter a free API key, your player name and your platform. |
| Rocket League | Official Stats API (local, port 49123). | Enter your in-game name. NEXUS writes `TAStatsAPI.ini` after you confirm. |

NEXUS checks the API and history sync where the game source allows it. Matches that arrive late wait in a pending queue and are retried automatically, without duplicates.

Games without a safe automatic data source (Apex Legends, Overwatch 2, Marvel Rivals) are listed in Auto Tracking with the reason. You can add sessions and matches for these games, or any custom game, by hand on Matches & Stats with **Add Manual Match**. NEXUS uses only background data sources: no overlay, no screen capture, no memory reading and no input automation.

## Features

- **Auto Tracking**: Turn on a game once. By default you start a session first and NEXUS records enabled games only while it is open. With **Track all games when Auto Tracking is enabled** in Settings, NEXUS detects a running game, starts a session, records each finished match and ends the session by itself. Each game has its own setup wizard, status and enable switch.
- **Dashboard**: Overview hero with greeting, live session status and quick actions, Your Games categories (only the games you played, each with equal width and a colour share bar), **Career** (all-time records, win streaks, play time and a 16-week activity heatmap), recent matches with bigger favorite stars, Edit/Open actions, a Favorites filter, tracking status and system sparklines. Optional widgets add Sessions, Tournament Snapshot, Match Insights and Recent Clips. The layout studio lets you drag widgets, resize them (half or full width), hide them, add them back or reset the layout. A **This week in clips** digest shows clips from the last 7 days, linked and favorite counts, folders and a top clip.
- **Sessions**: Sessions are grouped into collapsible game folders. Each session shows matches/replays and tracked matches in separate tables, with combined Games, Elims, Deaths, Assists, K/D, Wins and Clips. A **Linked Clips** section lists clips linked to the session by match or session time, with thumbnails, Play and Show in folder. Archived replays are named after the session when it ends (for example `Friday Ranked - Game 02.replay`) and move with the session folder when you rename it or change its game. **Organize Files** renames old archived replay files and folders for every finished session in one click. You can scan and import existing replays read-only into a new named session (or turn on automatic import in Settings), and share a whole session as a PNG image. **Recap Video** builds a short video from the session title, stats and linked clips. Add timed session notes (button, top-bar Note or `B` shortcut) that show in the session and recap. Select matches to move or split them into another session, or merge a session into another, with Undo for every action. Open a replay straight from the app with its Windows file association. **Export Bundle** saves one session as a `.nexus-session.zip` with stats, matches, notes, tags, optional replays and linked clips; **Import Bundle** previews and imports it as a safe copy with new IDs. Sessions, Matches & Stats, Auto Tracking, Compare and Tournaments share tabs at the top of the Sessions page. Each session also shows a timeline of replays, tracked matches and clips on one time scale. Stopping a session opens a recap with totals, best match, notes, replay files, Open buttons, Share Image and Open Folder. Deleting a session also removes its archived replays and tracked matches from NEXUS, and Undo brings them all back.
- **Replay Copies**: Keeps a second copy of archived replays in `Documents\Nexus Replays\<Game>\<session>`, for example `Documents\Nexus Replays\Fortnite\...` and `Documents\Nexus Replays\Valorant\...`. This folder is for replays only; clips are never copied into it and stay in your clip folders. Old replay copies in `Fortnite Replays Nexus` and `Replays Nexus` move into the new layout on sync. Sync now, verify SHA-256 checksums, run a safe test restore, open the folder and play copied replays with their Windows app. Sync runs automatically at startup, after a session stops, after automatic replay import, and in the background when archive replays change. The page groups sessions under collapsible game headers and lists unused copies left after session changes so you can review and remove them safely.
- **Search**: One page searches sessions, archived matches, tracked matches, clips, tournaments and notes. Filter by game, date range, win/loss, favorites and tags, and save views for later. Natural language queries such as "Fortnite wins with clips this week" or "Clips this month" are understood and shown as chips so you can see the active intent.
- **Insights**: Weekly (last 7 days) and monthly (last 30 days) reports compare with the previous period: games, wins, win rate, K/D, play time, best session, most improved game and top clips. Export CSV or share a PNG card.
- **Top Plays**: Pick a session or tournament to rank its linked clips into a playlist, play clips in the app and share the list as a PNG card.
- **Compare**: Compare one game at a time: two sessions or two matches. Both sides use the same layout and only offer choices for the selected game. You get K/D, K/D/A, kills, deaths, assists, damage, score, win rate and placement, game-specific extra stats, totals, match lists and a map/agent breakdown. Share Image exports the comparison as PNG.
- **Tournaments**: Store sessions as tournaments. Add existing sessions, detach them, or start a session linked to the tournament. Totals cover every linked session across all games (sessions, matches, wins, eliminations). Scoring rules are optional and start from generic presets; points, average points and average placement count archived replays and tracked matches from linked sessions (a win counts as placement #1).
- **Matches & Stats**: Search, filter and sort the match archive, export CSV, edit stats (placement, eliminations, deaths, assists, duration, damage dealt/taken, drop spot, tags, notes) and view analytics charts. **Add Manual Match** records Apex Legends, Overwatch 2, Marvel Rivals and custom games by hand into an existing or new session. Deleting a match also removes its linked tracked match, and Undo brings both back. Auto Tracking → History & stats adds search, favorites, session reassignment and tracked-match CSV export.
- **Clips**: Index `.mp4`, `.m4v`, `.mkv`, `.mov` and `.webm` files read-only from folders you choose. NEXUS shows thumbnails, plays clips in-app, and links clips automatically only when the clip time overlaps a replay's real start time and length (including tracked matches) or the session time. NEXUS reads replay time and length from the replay header and reads clip recorded time and length from the video when available; no minute window or guessed replay length is used. Clips show whether the time comes from the video, a manual entry or the file time. File-time-only clips are not auto-linked and wait in **Needs review**, where you can set a clip time or pick a replay by real time. Automatic links are rechecked when timing changes, manual links are kept, and old links move to review when they no longer overlap. The Clips page opens as a folder library: each folder card shows a cover frame from its newest clip, its folder name, clip count and linked count. Open a folder such as Fortnite or Roblox to enter its large clip gallery; use **All folders** to go back. Duplicate copies of the same video are grouped and counted once. Folder rescans reuse unchanged files and show progress in the background. It shows linked clips inside each session, supports manual link changes, favorites, tags and notes, and never changes your clip files. Folder cards also show the date range, total size, unlinked count and a hover preview, and you can choose the folder cover. Studio tools add bulk select, a Montage Builder with an optional title card, Auto Highlights, Quick Trim, a 1080 clip share card, Playlist mode and a Duplicate Cleaner that removes extra copies from the index only (files stay on disk and can be restored). Optional **OBS Studio** support connects to a local OBS WebSocket: set the host, port and password, test the connection, and press **Save OBS Clip** to save a Replay Buffer clip. NEXUS then rescans and links it; the password is stored with Windows DPAPI.
- **System Monitor**: Live CPU, GPU (3D), memory, network and disk charts, hardware overview, fixed drive usage and NEXUS memory (app + WebView2). CPU and GPU temperatures show `N/A` because Windows does not expose them to normal desktop apps.
- **Customization**: 10 theme presets plus custom colors, font style, font size, corner radius, density, transparency, background pattern, accent glow, animation switches and wallpapers. Save your own themes, export or import them as JSON, or reset to default. A quick light/dark toggle is always in the top bar.
- **Settings & Data**: Profile name and picture, default session mode, tray and startup behavior, notifications, archive guard, the guided tour and a shortcut list. Folder settings use clear folder cards (folder name, full path, Change Folder / Remove) instead of raw path inputs. Data & Repair keeps one automatic backup per day in a folder you can choose, manual and pre-update backups, restore preview, database export/import, undo for deleted items, integrity check and repair, a replay timing check with header-time fixes, clip-link recheck and warnings, an archive health check with relink/remove repairs, a storage planner that previews and moves selected session replay files with Undo, and a crash log. NEXUS keeps the newest 10 backups in total and deletes the oldest one whenever a new backup is created. Settings, Customization, Data & Repair and Info share tabs at the top of the Settings page; the sidebar shows seven primary sections. It also has a **Full Health Check** report for the database, archive, replay copies, tracking, clips, backups, disk space and app data with safe Fix buttons, plus **Off-PC Backup** to export and test a verified copy on a USB drive or OneDrive. Settings also has a migration bundle exporter and importer for a new PC (database, settings, themes, profile, archive manifest, checksums and optional replay files). Startup, the tray and the app run a quiet archive guard that warns when archived replays move or go missing. Release workflows support optional Authenticode signing with a Windows certificate.
- **Optional updates**: NEXUS checks GitHub at most once every 12 hours. A newer release shows an optional update window that you can close with **Later**, **Skip this version** or the X button; nothing is downloaded or installed unless you press **Update now**. **Update now** checks the SHA-256, saves a data backup and the previous app files, installs the update and restarts NEXUS. If the new version fails to start, the previous version is restored automatically; Settings also has Go Back and a manual Check for updates button. Settings, sessions, matches, tracked stats, clips and tournaments stay in `%LOCALAPPDATA%\NEXUS` and are never touched. The X button always quits NEXUS completely; low-power mode can still close the window to the tray when a tracked game starts, but it only shows a tray notice when the game ends and never opens the window by itself.
- **Info**: Creator links and a short overview of the app.
- **Auto Tracking health**: The Games & setup pane has a Tracking Health card with each game's setup state, last match, pending matches, clear issues and Setup or Sync history actions.
- **Shortcuts**: `Ctrl + K` opens the command palette (views, actions, sessions, tournaments, archived matches, tracked matches and clips), `Alt + 1…9` jumps between sidebar sections, `N` starts or stops a session, `B` adds a timed session note, `L` toggles the light theme, `/` focuses search in Matches or Clips and `?` shows all shortcuts.

## Your data and privacy

- **Everything stays local.** By default, NEXUS stores its data in `%LOCALAPPDATA%\NEXUS\`:
  - `nexus.db` — SQLite database for sessions, matches, tracked matches, tournaments, clips index, settings and profile.
  - `Replays\<Game>\<session>\` — read-only copies of archived .replay files (Fortnite and general replay sessions).
  - `backups\` and `logs\` — database backups and crash logs.
  - Set the `NEXUS_DATA_DIR` environment variable to use a different data folder (the UI smoke test uses this to run isolated).
- **Your files stay untouched.** Original replays are opened read-only and only copied; NEXUS renames only its own archived copies. Clips, background images and profile pictures are opened read-only. NEXUS never edits, moves or deletes your original replay or clip files.
- **Background only.** NEXUS does not inject into, read memory from or capture any game, and it does not launch games. It reads local game data or calls the game APIs you enable. It contacts GitHub only to check for and download updates.
- **Keys are protected.** API keys are stored encrypted with Windows DPAPI, are never shown again after saving and are never written to logs.
- **Sharing is PNG only.** Session and comparison images include only the player name, avatar, match stats and NEXUS branding. The share dialog can switch off the player name, avatar, match list (comparison only) and branding. Local file paths and private data are never added.
- **Encrypted replays are handled honestly.** For encrypted Fortnite replays NEXUS reads the outer metadata (date, duration, size) and lets you enter placement and other stats by hand.
- **No invented data.** Empty states appear when nothing is saved yet, and missing values show `N/A` or `—`.

## Build from source

Requirements: Windows 10 or Windows 11 (64-bit), the [.NET 10 SDK](https://dotnet.microsoft.com/download), and the WebView2 Runtime to run the app.

```powershell
# Restore, build and run the unit tests
dotnet restore NEXUS.sln
dotnet build src/Nexus.App/Nexus.App.csproj -c Release
dotnet test tests/Nexus.App.Tests/Nexus.App.Tests.csproj -c Release

# Create the self-contained win-x64 build in publish\NEXUS
dotnet publish src/Nexus.App/Nexus.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o publish/NEXUS
```

Run `publish\NEXUS\NEXUS.exe`.

### Installer

Install [Inno Setup 6 or 7](https://jrsoftware.org/isdl.php), then run:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
```

The script publishes the app and creates `dist\NEXUS-Setup-<version>.exe`. Pass `-SkipPublish` to package an existing `publish\NEXUS` folder.

### UI smoke test (optional)

The UI smoke test needs [Bun](https://bun.sh/) on Windows. It starts the published app with a temporary data folder, walks the main views and checks the UI. It never touches your real NEXUS data.

```powershell
bun scripts/ui-smoke.mjs publish/NEXUS/NEXUS.exe
```

## Project structure

```
src/Nexus.App/            WPF host, WebView2 bridge, services, models and wwwroot UI
tests/Nexus.App.Tests/    .NET unit tests (parsers, adapters, stats, comparison, data safety)
installer/NEXUS.iss       Inno Setup installer script
scripts/                  Installer build script and UI smoke test
.github/workflows/        build.yml (build and test on push; release on version tags) and release.yml (one-click release)
```

## Releasing

See [RELEASING.md](RELEASING.md) for the full guide. Releases use `MAJOR.MINOR.PATCH` starting at `1.0.0`; release titles read `NEXUS 1.0.0`, tags use `v1.0.0`, and the installer is `NEXUS-Setup-1.0.0.exe`. In short: open **Actions → Publish NEXUS Release → Run workflow**, enter a version such as `1.0.0` (no `v`), and run it. The workflow runs the tests, publishes the self-contained build, creates the portable ZIP and installer, creates the tag `v<version>` and publishes the GitHub Release with both files attached. The in-app update window reads the latest release from GitHub, downloads the installer (or the portable ZIP), installs it without removing your data, and starts NEXUS again by itself when the update is done.

## License

MIT — see [LICENSE](LICENSE).
