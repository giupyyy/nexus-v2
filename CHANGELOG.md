# Changelog

Notable changes to NEXUS are listed here. Release tags use `vX.Y.Z`.

## [0.8.0] - 2027-01-02

### Fixed

- **Wallpaper and background selection is reliable now.** Picking a wallpaper or your own picture in Customization saves the new image first and then shows it, so you no longer see the previous background, a wrong image, or a missing image while the app is saving.
- Repeated "Wallpaper applied." messages no longer stack up.
- The Image Dim slider now works when "Match colors to background image" is on. In this mode dim is capped at 55% and the slider adjusts it from 0% to 55%. Turn adaptive colors off to dim up to 90%.
- Tournament preset chips in the tournament editor now fill in the scoring rules when clicked.
- Dashboard: the clip player keeps its links to all matches, **Scan Clips** shows an error message instead of failing silently, and **Open History** / **All stats** open the History & stats tab directly.
- Replays that are still in progress can no longer be imported.
- Auto Tracking one-click setup turns tracking on only after the game config file is written. Closing the setup wizard refreshes the page.
- Session edit no longer accepts an empty name.
- Restoring a backup now reloads settings, profile and the saved look without a restart.
- Searching on Matches or Clips no longer re-renders a different page.
- A clip scan no longer stops when one clip folder is unreadable. Clip scanning and clip details now show clear messages when something fails.
- Settings: adding or removing a clip folder keeps your unsaved changes.

### Added

- Three new bundled wallpapers: **Sakura**, **Synthwave** and **Forest**.

## [0.7.1] - 2027-01-02

### Fixed

- The update window now hides the release download table from the notes, so the notes read cleanly next to the **Update now** button.

## [0.7.0] - 2027-01-01

### Changed

- **Updates are now required and automatic.** When NEXUS starts and a newer version exists on GitHub, an update window opens. It cannot be closed, skipped or postponed. Its button says **Update now**.
- **Update now** does everything by itself: downloads the update, checks its SHA-256, saves a data backup, installs the update, closes NEXUS and starts the new version again. You do not need to download files or click through a setup.
- The update check runs on every start. The "Check for updates when NEXUS starts" switch is removed from Settings.
- If a download or install fails, NEXUS shows the reason and you can choose **Update now** again. Nothing is changed when an update fails.

### Fixed

- The update helper waits for NEXUS to close and stops an old NEXUS process before replacing files, so the automatic restart after an update is reliable.

## [0.6.0] - 2027-01-01

### Fixed

- **Background images work again**: choosing a bundled wallpaper or your own picture in Customization now replaces the old image right away, without a restart. Adaptive colors follow the new image.
- Bundled wallpapers are found again after an update or when the app folder moves.
- Renaming a running session, or changing its mode or notes, is kept when the session stops.
- Leaving Settings right after typing your name no longer saves old profile data over a newer avatar.

### Added

- **Shuffle** button in Customization → Background Image applies a random bundled wallpaper.

### Changed

- Customization keeps its scroll position and stops reloading the wallpaper list on every change.
- Nav badges no longer disappear after a theme change (the sidebar is no longer rebuilt while you drag sliders).

## [0.5.0] - 2027-01-01

### Added

- **Update window**: when a newer version is on GitHub, NEXUS opens an update window with the release notes. **Update now** downloads the correct package (installer for installed builds, ZIP for portable builds), verifies its SHA-256, saves a data backup, replaces only the app files and restarts NEXUS. **Later** closes the window. **Skip this version** hides it until a newer version exists.
- **Automatic update checks**: NEXUS checks for updates shortly after the interface opens. A new Settings switch turns this off.
- Settings and data stay untouched during an update: the database, settings, backups, replays and clips live in `%LOCALAPPDATA%\NEXUS`, outside the app folder.

### Changed

- The manual **Check for Updates** button in Settings now shows an **Update now** button when a new version is found.
- Removed stale "time ranges" text from the tour and Info page.

## [0.4.1] - 2027-01-01

### Fixed

- The installer no longer asks "Install for me only" or "Install for all users". It always installs for the current user and needs no admin rights.

## [0.4.0] - 2027-01-01

### Changed

- Compare is simpler: choose two sessions or two matches. Time ranges, quick presets and the per-match trend chart are removed.
- The Info page and README now link to the new Discord server: https://discord.gg/2AgcfFnRRq.

### Fixed

- Deleting a session now also deletes its archived replays and tracked matches, so you no longer delete them one by one in Matches, Tracker and Compare. Undo restores the session with all of them.
- Deleting a match also removes its linked tracked match (and the other way round). Undo restores both.

## [0.3.0] - 2027-01-01

First public release for Windows 10 and Windows 11 (64-bit).

### Highlights

- **Auto Tracking** for seven games: Fortnite, Valorant, Counter-Strike 2, League of Legends, Dota 2, PUBG: Battlegrounds and Rocket League. Games start and end sessions automatically; late matches wait in a pending queue and retry without duplicates.
- **Dashboard** with an overview hero (greeting, live session status, quick actions), per-game tiles, recent matches, tracking status, system sparklines and optional widgets. The layout studio lets you drag, resize, hide and add widgets.
- **Sessions** grouped into collapsible game folders, with separate archived replay and tracked match tables, combined totals and per-game archive folders.
- **Compare** one game at a time: two sessions, two matches or two time ranges, with equal side pickers, same-game options only, game-specific extra stats, totals, match lists, trend chart, map/agent breakdown and PNG sharing.
- **Share images** for sessions and comparisons, including extra stat rows, with switches for player name, avatar, match list (comparison only) and NEXUS branding. Sharing is PNG only.
- **Matches & Stats** library with search, filters, sorting, CSV export, manual stat editing (including deaths and assists) and analytics charts.
- **Tournaments** with presets, custom scoring thresholds and automatic point totals.
- **Read-only Clips library** with thumbnails, in-app playback, timestamp-based match suggestions, favorites, tags and notes.
- **System Monitor** with CPU, GPU, memory, network and disk charts, hardware overview, drive usage and NEXUS own memory (app + WebView2).
- **Customization** with 10 theme presets, custom colors, fonts, layout sliders, background patterns, glow, animations, wallpapers, saved themes, JSON export/import, light theme and reset.
- **Data & Repair**: daily automatic backups, manual backups, database export/import, undo for deleted items, integrity check, repair and crash log.
- **First-run guided tour**, command palette (`Ctrl + K`) and keyboard shortcuts.
- **Info** page with creator links and a short app overview.

### Fixed

- Compare no longer drops a new game, mode or picker choice while a comparison is still loading. Pickers and results always stay in sync.
- Archived Fortnite matches now store deaths and assists. Older rows get deaths filled from placement (a win has 0 deaths, a loss has 1), and archive views show the columns.
- Tracked and archived copies of the same replay no longer count twice in session totals or session detail.
- Sessions page actions stay on one row, and archive table dates stay on one line.
- Chart axes use clean, whole-number ticks instead of fractional or uneven values.
