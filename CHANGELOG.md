# Changelog

Notable changes to NEXUS are listed here. Releases use `MAJOR.MINOR.PATCH` (starting at `1.0.0`), tags use `vX.Y.Z`, and release titles use `NEXUS X.Y.Z` without the `v`.

## [1.0.0] - 2027-01-02

### Added

- **Smart recaps.** Build a weekly or session recap from the dashboard or session page. NEXUS picks the best clips, adds short best-moment cuts, a title card and export lines, and makes one video in the background.
- **Background export queue.** Montage, trim and recap exports now run in a queue with progress, cancel, retry and remove. Finished jobs show the output path and can open the exports folder. NEXUS validates the output video and audio streams and cleans temporary work folders.
- **Share-ready videos and privacy.** Montage and trim exports can use landscape (16:9), square (1:1) or vertical (9:16) video, 720p or 1080p, a target file size, burned-in titles and stripped metadata. Share cards let you hide the file name, date, size and folder.
- **Watch clip folders automatically.** NEXUS watches clip folders, waits for OBS or recorder files to finish, indexes new clips without Rescan, and refreshes covers and the digest.
- **Local highlight detection.** Optional local sound and motion analysis scores clips for Auto Highlights and picks the best 15 seconds for smart cuts. Nothing leaves the PC.
- **Search inside clips.** Optional local text search covers manual transcripts, matching `.srt`/`.vtt`/`.txt` sidecar files and local Whisper output when Whisper is installed. On-screen text is searchable when supplied as a sidecar or transcript.
- **Safe disk cleanup.** The Duplicate Cleaner compares copies side by side and can move extras to the Windows Recycle Bin. Data & Repair shows temporary export files, backups, exports and reclaimable space, and can clean only NEXUS temporary work folders.
- **Review queue and bulk undo.** Review suggested clips in a queue, link the suggested replay or apply high-confidence links in a batch. Bulk favorite, tag and remove actions can be undone.
- **Move NEXUS to a new PC.** The Settings wizard exports a bundle, imports it on the new PC and checks clip folders, with buttons to pick a new location for missing folders.
- **Smart titles and tags.** Clips linked to matches get automatic titles and tags such as `Fortnite · Win · 14 elims`. They appear in clip cards, search and export file names.
- **Release naming.** Releases now use a clear `MAJOR.MINOR.PATCH` scheme with release titles shown as `NEXUS 1.0.0` (tags stay `v1.0.0`).

## [0.22.0] - 2027-01-02

### Fixed

- **Close button always quits.** The X button now exits NEXUS completely on the first click. NEXUS no longer hides the window to the tray or reopens itself after you close it. Low-power mode still closes the window when a tracked game starts, but it only shows a tray notice when the game ends and never opens the window by itself.
- **Updates are optional.** Startup checks run at most once every 12 hours. The update window can be closed with **Later**, **Skip this version** or the X button. Nothing is downloaded or installed unless you press **Update now**. Manual checks still show the update window.
- **Settings cleanup.** The old close-prompt and close-to-tray toggles are gone.

### Added

- **Montage Builder.** Select clips, reorder them, add an optional title card and export one montage video.
- **Auto Highlights.** Ranks clips by favorites, linked matches, tags and recency, shows the reasons and builds a montage from the picks.
- **Trim & share export.** Set a start and end time with presets and save a trimmed copy without changing the original.
- **Bulk select.** Select clips in a folder to favorite, tag, build a montage, trim or remove from the index.
- **Richer folder cards and cover picker.** Folder cards show the date range, total size, unlinked count and a hover preview. Pick which clip is the folder cover.
- **Playlist mode.** Play a folder as a playlist with next/previous, shuffle, autoplay and speed controls.
- **Clip share card.** Build a 1080 × 1080 PNG card for a clip, save it or copy a text summary.
- **Natural language search.** Search phrases like "Fortnite wins with clips this week" or "Clips this month" and see how the query was understood.
- **Duplicate cleaner.** Duplicate groups list every copy so you can pick which one to keep. Extra copies leave the index only; files stay on disk, and hidden copies can be restored.
- **Session recap video.** Build a video from a session title, stats and linked clips.
- **Weekly clip digest.** The Dashboard shows clips from the last 7 days, linked and favorite counts, folders and a top clip.

## [0.21.0] - 2027-01-02

### Changed

- **Clip folders open like albums.** The Clips page now starts with a folder library. Each folder shows a cover frame from its newest clip, the folder name, clip count and linked count. Open a folder to enter its large clip gallery, with search, Favorites, Needs review and the Tools menu. Use **All folders** to go back.
- **Tour text.** The guided tour now explains the folder library and the folder gallery.

## [0.20.0] - 2027-01-02

### Added

- **Clip folders by game.** The Clips page groups clips under collapsible folder headings by folder name, for example Fortnite and Roblox, instead of a folder dropdown on the top line. Every folder shows its clip count and linked count. Cards no longer repeat the folder name.

### Changed

- **Shorter sidebar with page tabs.** The sidebar now shows seven primary sections. Matches & Stats, Auto Tracking, Compare and Tournaments sit under the Sessions page tabs. Customization, Data & Repair and Info sit under Settings tabs. Search sits under Insights tabs.
- **Quieter Clips toolbar.** Search, Favorites and Needs review sit with the clip list. Recheck Links, Top Plays and OBS Settings moved into a Tools menu. Save OBS Clip and Rescan Folders stay visible.
- **Backups keep the newest 10 in total.** Every new automatic, manual, safety or pre-update backup deletes the oldest backup when the folder has more than 10 backups.

## [0.19.1] - 2027-01-02

### Fixed

- **Health check Open buttons.** The Open button on Replay Archive, Database, Backups and Free Disk Space warnings now scrolls to the matching card on Data & Repair instead of reloading the same page. The Archive Guard warning toast also opens Archive Health directly.

## [0.19.0] - 2027-01-02

### Added

- **Old clip links rechecked with link source.** Clips now keep whether a link is automatic or manual. Automatic and old links are checked against exact replay time; manual links are skipped. Old links that do not overlap move to Needs review instead of staying linked.
- **Clip time source, review state and manual time.** Clips show whether the time comes from the video, a manual entry or the file time. File-time-only clips are not auto-linked and appear under Needs review with suggested replays. You can set or clear a manual clip time and pick a replay from a list with real start and end times and gap or overlap labels.
- **Session timeline.** Session detail shows replays, tracked matches and clips on one time scale. Click a clip bar to play it.
- **Replay timing checks in Data & Repair.** A new card checks replay header start time and length against stored matches and session times, lists issues and lets you apply the replay header time, dismiss a warning or recheck links.
- **Incremental clip scan with progress.** Clip rescans reuse unchanged files, read only new or changed files and show progress while they run in the background.
- **Duplicate clip grouping.** Clips with the same content hash are grouped and counted once in Clips, sessions, Top Plays, Insights, Search, notes and bundles. The visible clip shows how many copies exist.

### Changed

- **Clip links recheck when timings change.** Applying replay timing or changing match timing rechecks automatic links. When a stored match time differs from the replay header, NEXUS uses the header time and shows a warning in the session and in Data & Repair.

## [0.18.0] - 2027-01-02

### Changed

- **Clips link by real replay time, not by an estimate.** NEXUS now reads each replay's real start time and length from its header and refreshes the stored match timing when it differs. A clip links to a replay only when the clip's time range overlaps that replay's time range. NEXUS also reads the clip's recorded time and length from MP4, MOV, M4V, MKV and WebM files when the video provides them; otherwise the file time is used as a single point. The old ±15-minute window and guessed 25-minute replay length are removed, so a clip close to a replay but outside it is no longer linked.
- **Settings and clip views.** The minute window setting is removed and Settings explains exact replay timing. Clips now show their recorded time and real length when available. Old saved window values are ignored.

### Fixed

- **Replay header timestamp parsing.** Replay start time is now read correctly from both raw UTC ticks and DateTime binary values.

## [0.17.0] - 2027-01-02

### Added

- **Clips linked to sessions.** Sessions now show a Linked Clips section with thumbnails, filename, time, linked match or session label, in-app Play and Show in folder. Clips are linked automatically by match time and by session time, including tracked matches (Valorant, CS2, League of Legends, Dota 2, PUBG, Rocket League and others) and sessions with no replay file. The session recap and Top Plays also include these clips.
- **Clear folder pickers.** Replay folder, archive folder, backup folder, Replay Copies folder, Off-PC backup folder and clip folders now show a folder card with the folder name and full path. Use Change Folder or Remove instead of typing raw paths.

### Changed

- **Clip timing setting explained.** The setting is now labelled "Link clips within (minutes)" with a badge and a plain hint: a clip saved up to 15 minutes before or after a match is linked to it and shown in that session. The hint updates as you change the number.
- **Clips and session views.** Clips page counts and labels now include clips linked to tracked matches or session time. Searches, Insights, Top Plays, session notes and session bundles include those clips. Session detail labels matches clearly and marks manual entries instead of showing them as missing replays.

### Fixed

- **Manual matches are not missing replays.** Archive Health, Archive Guard and session recap no longer flag manual or data-only matches as missing replay files.
- **Safer imports and manual adds.** A rejected manual match no longer leaves an empty session, and importing only duplicate or live replays no longer creates an empty session or folder.
- **Session tools keep clip links.** Merge, Move and Split move linked clips with their matches, and Undo restores clips. Restoring deleted sessions, matches and tracked matches restores their clip links.
- **OBS actions no longer freeze the window.** OBS connection test and Save OBS Clip run off the UI thread.
- **Consistent session points and health checks.** Session detail tournament points match the session list. Health Check warns about unused replay copies and points to Settings for clip folders.
- **Safer Replay Copies sync.** Background sync, manual sync and Health Fix share one lock, so they cannot write the same copy at the same time.

## [0.16.0] - 2027-01-02

### Added

- **Full Health Check.** Data & Repair checks the database, replay archive, `Nexus Replays` copies, Auto Tracking, clip folders, automatic backups, free disk space and app data in one report. It shows pass/warn/fail rows with safe Fix buttons and links to each page.
- **Off-PC backup.** Export a verified database backup to a USB drive, OneDrive or another folder outside NEXUS data. Test Restore validates the newest external copy in a temporary folder.
- **Self-healing Replay Copies.** `Nexus Replays` now watches the archive and mirror folders in the background, syncs new or changed replays with retries for locked files, and lists unused copies left after session changes. Review and remove selected unused copies without touching active copies or source files.
- **Manual tracking for unsupported games.** Matches & Stats has Add Manual Match for Apex Legends, Overwatch 2, Marvel Rivals and custom games. Pick an existing session or create one, then enter placement, eliminations, deaths, assists, damage, duration, map, agent, tags and notes.
- **OBS Studio clip saving.** Clips has optional local OBS WebSocket support. Set the host, port and password, test the connection, and save a Replay Buffer clip into your clip folders. NEXUS then rescans and links clips. The password is stored with Windows DPAPI.
- **Single-session review bundle.** Sessions can export one session as a `.nexus-session.zip` with stats, tracked matches, notes, tags, optional replays and linked clips. Import previews the bundle and creates a safe copy with new IDs; sources are never changed.
- **Optional trusted code signing.** Release and build workflows can sign the app and installer with a Windows code-signing certificate from repository secrets (`WINDOWS_CERT_BASE64` + `WINDOWS_CERT_PASSWORD` or `WINDOWS_CERT_THUMBPRINT`). SHA-256 checksums are attached to releases, and valid Authenticode signatures are checked on updates. Unsigned builds still work until a certificate is configured.

### Changed

- **Replay Copies page.** Active session folders are grouped under collapsible game headers with folder paths, and a new Unused Copies card lists old copies with select-all and safe removal.
- **UI polish across every view.** Better spacing, responsive toolbars and cards, modal scrolling, focus rings, long-text wrapping, clearer status badges, improved dark/light contrast, OBS buttons and manual-add help on Auto Tracking.
- **No goals or achievements.** The Career Dashboard widget now shows only records, streaks, play time and the activity heatmap. The achievements block, achievement API fields and related copy were removed. NEXUS has no goals feature.

## [0.15.2] - 2027-01-02

### Changed

- **Replay Copies folder renamed to `Nexus Replays`.** The default folder is now `Documents\Nexus Replays`, not `Fortnite Replays Nexus` or `Replays Nexus`. Saved default paths from older versions switch to the new folder.
- **One subfolder per game.** Every replay copy now uses `Nexus Replays\<Game>\<session>\<file>.replay`, even when only Fortnite replays exist. For example: `Documents\Nexus Replays\Fortnite\Friday Ranked\...` and `Documents\Nexus Replays\Valorant\Friday Ranked\...`.
- **Replays only, no clips.** The Replay Copies folder no longer copies clips or creates `_Clips`. Clips stay in your clip folders and the Clips page. The clip copy toggle and clip copy counts were removed from the Replay Copies page.
- **Old replay copies move automatically.** When sync runs on the default folder, replay files in `Documents\Fortnite Replays Nexus` and `Documents\Replays Nexus` move into `Documents\Nexus Replays\<Game>\<session>`. Identical old duplicates are removed, and source files are never touched.
- **Replay Copies page.** The page now shows `Nexus Replays`, per-game session folders and game folder counts. It no longer shows mirrored clips.

## [0.15.1] - 2027-01-02

### Changed

- **Replay Copies layout for other games.** With only Fortnite replays, copies stay in `Documents\Fortnite Replays Nexus\<session>`. When archived replays from other games are available, copies use `Documents\Replays Nexus\<Game>\<session>`. For example: `Documents\Replays Nexus\Fortnite\Friday Ranked\...` and `Documents\Replays Nexus\Valorant\Friday Ranked\...`. Clips stay under `_Clips`. A saved default folder still follows this rule, and a custom mirror folder gets game folders when other-game replays exist.
- **Replay Copies page.** The layout text and session list show the game and session folders.
- **Storage and docs.** Storage sizes use the active mirror root, and the README and changelog describe the new layout.

## [0.15.0] - 2027-01-02

### Added

- **Replay Copies.** NEXUS keeps a second copy of archived replays in a separate folder, `Documents\Fortnite Replays Nexus` by default. Each session gets its own folder. Clips can be copied too under `_Clips`. The Replay Copies page shows sync status, copies new files, verifies SHA-256 checksums and runs a safe test restore. Open plays a copied replay with its Windows app (Fortnite for `.replay` files) and you can also show it in Explorer.
- **Live session notes.** Add timed notes during or after a session from the Sessions page, the top-bar Note button or the `B` shortcut. Notes show their time offset, the nearest match or linked clip, the session page and the session recap.
- **Unified Search.** One page searches sessions, archived matches, tracked matches, clips, tournaments and notes. Filters cover game, date range, win/loss, favorites and tags. Save views and apply or delete them later.
- **Background archive guard.** A quiet check every few minutes in the tray and in the app warns when archived replay files or folders move or go missing. Open Archive Health to relink the file. The guard can be turned off in Settings.
- **Tracking Health Center.** Auto Tracking shows a health card with each game's setup state, last match, pending matches, clear issues and setup or history sync actions.
- **Session organizer.** Select matches in a session to move them to another session or split them into a new one, or merge a whole session into another. Every organizer action has Undo.
- **Weekly and monthly insights.** Reports compare the current week (last 7 days) or month (last 30 days) with the previous period: games, wins, win rate, K/D, play time, best session, most improved game and top clips. Export CSV or share a PNG card.
- **Storage planner.** Data & Repair shows disk use for the replay archive, clips, backups, mirror copies and database, lists session sizes and safely moves selected session replay files to a chosen folder after a preview. Undo moves them back and restores all paths.
- **Migration bundle for a new PC.** Export one `.nexusbundle.zip` with the database (settings, themes, profile), archive manifest and SHA-256 checksums, plus optional replay files. On the new PC, preview the bundle and import it; a safety backup is created first.
- **Top Plays.** Pick a session or tournament to rank its linked clips into a playlist. Play clips in the app and share the list as a PNG card.

### Improved

- **Open replays in the app.** Sessions, the session recap and Replay Copies have Open replay buttons that start the copied `.replay` file with its Windows file association.
- **Session recap.** Shows session notes beside the match summary and adds Open buttons for replay files.
- **Shortcuts and command palette.** `B` adds a timed note during a session. The palette includes Add Session Note.
- **Mirror sync.** Automatic sync runs at startup, after a session stops and after automatic replay import. The mirror folder can be changed on the Replay Copies page.
- **Tests.** 33 new unit tests cover the mirror, notes, organizer, search, tracking health, insights, storage, guard, migration and top plays.

## [0.14.0] - 2027-01-02

### Added

- **Archive health check and safe repair.** Data & Repair scans archived replay files and folders. Missing files can be relinked to their moved `.replay` file, dead or duplicate entries can be removed with Undo, and orphan replay files are listed with a copy-path action. No disk file is deleted by a repair.
- **Custom backup folder and restore preview.** Pick a backup folder in Settings; daily automatic backups, manual backups, pre-update backups and safety backups use it. Before a restore, NEXUS shows what the backup contains (sessions, matches, tracked matches, tournaments, clips and profile).
- **Automatic replay import.** Optional setting checks the replay folder every 20 seconds and copies new finished replays into one new imported session. Files still being written and live replays are skipped.
- **Session recap after stop.** Stopping a session opens a recap with totals, best match and replay files, plus Share Image and Open Folder buttons.
- **Update rollback.** The app files from before an update are saved. If a new version fails to start, NEXUS restores the previous version automatically. Settings has a Go Back button for manual rollback after an update.
- **Clip auto-link setting.** Rescans link clips near a match time automatically (on by default). Links can still be changed by hand on the Clips page.

### Improved

- **Replay import defaults to a new session.** The import dialog always starts on Create a new imported session and offers an optional session name field before import. Choose an existing session only when you want one.
- **Dashboard Recent Matches actions.** Bigger favorite star, an Actions column with Edit and Open buttons, and a Favorites filter.
- **Command palette commands.** Added Back Up Now, Organize Replay Files, Open Backups Folder and Check Archive Health.
- **Private share option.** Share cards can hide the player name and avatar, show or hide stat tiles, and remember these choices for next time.
- Session folders and missing archive paths are reported in Data & Repair; pre-update backups have their own label.

## [0.13.0] - 2027-01-02

### Added

- **Organize Files button in Sessions.** One click renames archived replay files and folders for every finished session so they match the session name, and moves them under the right game folder. Active sessions are skipped until they end. A message shows how many files were renamed.
- **Star favorites from the Dashboard.** Recent Matches has a star button on every row. Toggle a favorite without opening History & stats; the match is not marked as corrected.

### Improved

- **Replay import flow checked end to end.** The Scan & Import dialog explains that archived copies are named after their session; importing a replay creates a named copy, leaves the original untouched, and detects duplicates on the next scan.
- **CSV exports verified.** Tracked match CSV and archived match CSV can write to a chosen path and include the favorite flag, session names and all archive columns.
- **Updated the SQLite database library** to Microsoft.Data.Sqlite 10.0.16 and removed two redundant package references. This clears the high-severity package warning from earlier builds.
- Tour copy and tests cover the new Organize Files action and replay naming.

## [0.12.0] - 2027-01-02

### Added

- **Replay files are renamed after the session.** Finished `.replay` copies now get clear names that match the session (for example `Friday Ranked - Game 01.replay`) and live in the session folder under its game. Imported replays are named after their imported session right away.
- **Renaming a session renames its replays and folder.** Edit a session name and NEXUS moves the archive folder and every archived replay file to the new name, then updates the library. Session details show the archived file name, with the original file name in the tooltip.
- Stop and edit notifications say when replay files were renamed.

### Changed

- **Weekly goals are removed.** The Career widget no longer has goals, the goals dialog and `goals:save` command are gone, and goal fields were removed from settings and the Career API. The widget is now called **Career** and shows records, streaks, play time, the 16-week activity heatmap and achievements.
- Dashboard layout preview, tour text, README and UI smoke tests match the new Career widget.

## [0.11.0] - 2027-01-02

### Added

- **Career & Goals dashboard widget.** Shows all-time records (most eliminations, best K/D, most played game, best day), current and best win streaks, total play time, a 16-week activity heatmap, 12 unlockable achievements and weekly match/win goals. Set goals with **Set Goals**; progress bars show this week's matches and wins.
- **Favorite tracked matches.** Star any tracked match in Auto Tracking → History & stats, then filter with **Favorites**. Stars also show in Recent Matches on the Dashboard.
- **Search in tracked stats.** Search tracked matches by game, map, agent, mode, notes or result, and see how many rows match. Older matches (up to 400) are no longer cut off at 30.
- **Move tracked matches to another session.** The match details dialog now has a Session picker, so a match can join a session (and its tournament) later.
- **Export tracked matches to CSV.** New **Export CSV** button in History & stats exports every tracked match with date, game, session, result, K/D/A, damage, placement, duration, favorite and notes.
- **Smarter command palette.** Ctrl+K now also finds tracked matches and clips. Opening a tracked match jumps to History & stats and highlights it; clips open filtered.

### Improved

- **Tournament scoring now counts tracked matches from every game.** Points, average points and average placement use archived replays and tracked matches from linked sessions (a win counts as placement #1; eliminations score per kill; the same replay is never counted twice). Session point totals include tracked points too.
- Saved dashboard layouts from older versions reset once so the new Career & Goals widget appears.
- Tour steps, README and widget descriptions describe Career & Goals, tracked scoring and command palette search.

## [0.10.0] - 2027-01-02

### Added

- **Sessions first by default.** New setting **Track all games when Auto Tracking is enabled** (off by default). When it is off, NEXUS records nothing until you start a session; enabled games are recorded only while that session is open. Turn it on to keep the old behaviour where enabled games start and end sessions by themselves.
- **Start Session game picker.** Choose a game or **Any game**. General sessions collect matches from whichever enabled game you play and sit in their own **Any game** folder.
- **Tournaments are now session folders.** Add or remove existing sessions, start a new session straight from a tournament, and see one set of totals for every linked session: sessions, matches, wins, eliminations and optional points. Scoring rules are optional and use generic presets.
- **Your Games categories.** The dashboard shows only the games you actually played, each with the same width (one game = 100%, two = 50/50, three = 33% each) and a colour share bar. With no games played yet, all supported games show as equal tiles.

### Changed

- NEXUS no longer presents itself as a Fortnite app. Dashboard, sessions, settings, start-session, import, data and info screens use multi-game wording and generic default session modes. Fortnite replays stay available as one game source in the replay archive.
- The default replay folder is only filled in when an Unreal replay folder exists on the PC; the replay archive is optional.
- Dashboard widgets renamed: **Match Insights**, **Sessions**, and **Tournament Snapshot** now shows sessions, matches, wins and points.
- Pending matches saved after a game closes now attach to manual sessions as well as automatic sessions.
- The player-facing session and stop dialogs are no longer tied to replay watching.

## [0.9.0] - 2027-01-02

### Fixed

- **Updates now reopen NEXUS by itself.** The update helper waits for NEXUS and its WebView2 processes to close, runs the installer with a log file, retries if needed, and starts NEXUS again when the update is done. The installer also closes a running NEXUS before copying files, so a partial update can no longer leave old interface files behind (the cause of the "previous wallpaper" bug).
- **Wallpaper selection now always shows the selected image.** The interface cache is disabled at startup so updated screens are loaded fresh, and the theme toggle keeps your full dark theme (preset, colors, pattern, glow, adaptive background) when you switch to light and back.
- Slow pages can no longer replace the page you clicked last (each view gets a fresh root and stale views are ignored).
- Clip scan keeps clips from a configured folder that is offline or unreadable, instead of deleting them from the library.
- The safety backup keeps the newest 5 files instead of growing forever.
- Importing replays as a new session no longer adds them to the running session; imported sessions are standalone and completed. The import target list shows only Fortnite sessions.
- Auto Tracking no longer re-checks already imported replays during catch-up scans.
- GPU VRAM now shows values above 4 GB correctly (read from the Windows registry).
- The stats trend line uses one metric for the whole line (kills, else damage, else score).
- Deleting a session removes its matches, tracked matches and session in one database transaction.
- The default replay archive folder is now inside the NEXUS data folder.
- Restoring a backup reconfigures Auto Tracking folders immediately.
- Keyboard: Ctrl+K no longer opens the palette behind a modal or the tour; Escape closes an open dropdown without also closing the modal; Alt+1…9 only works when no modal or tour is open; dialogs trap focus, focus the first field, and return focus when closed; dropdowns support arrow keys, Home, End and Tab.
- The top bar session button is only rebuilt when its state changes, so it no longer steals keyboard focus every second.

### Improved

- **New tour:** 12 short steps with icons, an accurate step counter, one dim layer, the primary button focused, arrow-key and Tab support, and Skip on restarted tours.
- Settings now save automatically shortly after a change (and when you leave the page), so edits are no longer lost.
- Dashboard game tiles open that game's History & stats tab directly. **Scan Clips** without a clips folder opens Settings with a clear message.
- Command palette: removed the duplicate **Customize Appearance** entry, added **Check for Updates**, and **Rescan Clips** now shows an error if it fails.
- Update notes show more lines and strip markdown code and link syntax.
- Deleting sessions, matches and tournaments, exporting CSV, linking clips and opening folders now show an error message if something fails, and buttons are disabled while the action runs.
- Tournament preset chips also reset **Max elim points**.
- Matches delete keeps your search and sort.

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
