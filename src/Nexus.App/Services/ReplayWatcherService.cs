using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

/// <summary>
/// Watches the configured replay folder (.replay files, strictly read-only) and archives copies of new
/// replays into the active session folder as Game 1, Game 2, ...
/// Original replay files are NEVER modified, moved, or deleted.
/// </summary>
public sealed class ReplayWatcherService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly TournamentService _tournaments;
    private readonly object _sync = new();
    private readonly object _archiveSync = new();
    private FileSystemWatcher? _watcher;
    private Timer? _pollTimer;
    private SessionRecord? _activeSession;
    private readonly Dictionary<string, (long Size, DateTime LastSeenUtc)> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    // Source replays already handled in the current session (archived or duplicate).
    // The safety catch-up scan skips them so the same file is not re-hashed every few seconds.
    private readonly HashSet<string> _settledSourcePaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastArchivedLabel;
    private string? _lastArchivedAtUtc;
    private string? _lastError;
    private bool _disposed;

    public event Action<MatchRecord>? ReplayArchived;
    public event Action<WatcherStatus>? StatusChanged;

    public ReplayWatcherService(DatabaseService db, SettingsService settings, TournamentService tournaments)
    {
        _db = db;
        _settings = settings;
        _tournaments = tournaments;
        _activeSession = _db.GetActiveSession();
        if (_activeSession != null)
        {
            StartWatchingInternal();
        }
    }

    public WatcherStatus GetStatus()
    {
        var source = _settings.Current.ReplaySourceFolder;
        bool exists = !string.IsNullOrWhiteSpace(source) && Directory.Exists(source);
        int count = 0;
        if (exists)
        {
            try
            {
                count = Directory.EnumerateFiles(source, "*.replay", SearchOption.TopDirectoryOnly).Count();
            }
            catch
            {
                count = 0;
            }
        }

        return new WatcherStatus
        {
            IsWatching = _watcher != null && _activeSession != null,
            SourceFolder = source,
            SourceFolderExists = exists,
            SourceReplayCount = count,
            LastArchivedLabel = _lastArchivedLabel,
            LastArchivedAtUtc = _lastArchivedAtUtc,
            LastError = _lastError
        };
    }

    public SessionRecord StartSession(string name, string mode, string? tournamentId, string notes, string? game = null)
    {
        // Known games use their short id. Empty or unknown values make a general (any game) session.
        var normalizedGame = string.IsNullOrWhiteSpace(game) ? string.Empty : GameCatalog.Get(game.Trim())?.Id ?? string.Empty;
        lock (_sync)
        {
            if (_activeSession != null)
            {
                // Complete previous active session gracefully and finalize its replay names.
                CompleteActiveSessionLocked();
            }

            var safeName = SanitizeFolderName(string.IsNullOrWhiteSpace(name) ? $"Session {DateTime.Now:yyyy-MM-dd HH-mm}" : name.Trim());
            var archiveDir = BuildArchiveDir(normalizedGame, safeName);
            Directory.CreateDirectory(archiveDir);

            var session = new SessionRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = string.IsNullOrWhiteSpace(name) ? $"Session {DateTime.Now:MMM dd · HH:mm}" : name.Trim(),
                Mode = string.IsNullOrWhiteSpace(mode) ? _settings.Current.DefaultGameMode : mode.Trim(),
                TournamentId = string.IsNullOrWhiteSpace(tournamentId) ? null : tournamentId,
                StartedAtUtc = DateTime.UtcNow.ToString("O"),
                Status = "active",
                ArchivePath = archiveDir,
                Notes = notes?.Trim() ?? string.Empty,
                Game = normalizedGame,
                Source = "manual"
            };

            _db.InsertSession(session);
            _activeSession = _db.GetSessionById(session.Id) ?? session;
            _pendingFiles.Clear(); _settledSourcePaths.Clear();
            _lastError = null;
            StartWatchingInternal();
        }

        NotifyStatus();
        return _activeSession!;
    }

    /// <summary>The open session (active), or null. Safe to call from any thread.</summary>
    public SessionRecord? GetOpenSession()
    {
        lock (_sync) return _activeSession;
    }

    /// <summary>Keeps the running session in memory in sync when the user edits it.</summary>
    public void SyncActiveSession(SessionRecord updated)
    {
        lock (_sync)
        {
            if (_activeSession == null || !string.Equals(_activeSession.Id, updated.Id, StringComparison.OrdinalIgnoreCase)) return;
            _activeSession.Name = updated.Name;
            _activeSession.Mode = updated.Mode;
            _activeSession.TournamentId = updated.TournamentId;
            _activeSession.Notes = updated.Notes;
            _activeSession.Game = updated.Game;
            _activeSession.ArchivePath = updated.ArchivePath;
        }
    }

    public SessionRecord? StopSession()
    {
        SessionRecord? stopped;
        lock (_sync)
        {
            StopWatchingInternal();
            if (_activeSession == null) return null;
            _activeSession.Status = "completed";
            _activeSession.EndedAtUtc = DateTime.UtcNow.ToString("O");
            _db.UpdateSession(_activeSession);
            OrganizeSessionArchiveCore(_activeSession);
            stopped = _db.GetSessionById(_activeSession.Id) ?? _activeSession;
            stopped.RenamedReplayCount = _activeSession.RenamedReplayCount;
            _activeSession = null;
            _pendingFiles.Clear(); _settledSourcePaths.Clear();
        }

        NotifyStatus();
        return stopped;
    }

    public void Reconfigure()
    {
        lock (_sync)
        {
            StopWatchingInternal();
            if (_activeSession != null)
            {
                StartWatchingInternal();
            }
        }
        NotifyStatus();
    }

    /// <summary>
    /// Automatic tracking session. Reuses a running manual session, or creates an auto session
    /// named after the game. For replays the replay watcher starts so new replays are archived.
    /// When createIfMissing is false, an open manual session for this game (or a general session) is required.
    /// </summary>
    public SessionRecord? EnsureAutoSession(string game, string gameName, string mode, bool watchReplays, bool createIfMissing = true)
    {
        lock (_sync)
        {
            if (_activeSession != null && (string.IsNullOrEmpty(_activeSession.Game) || _activeSession.Game == game))
            {
                if (_activeSession.Game != game)
                {
                    // Manual session started before the game: attach the game to it.
                    _activeSession.Game = game;
                    _db.UpdateSession(_activeSession);
                }
                if (watchReplays && _activeSession.Source == "manual" && _watcher == null)
                {
                    StartWatchingInternal();
                }
            }
            else
            {
                if (!createIfMissing)
                {
                    // Session-required mode: never replace an open session or start recording without one.
                    return null;
                }

                if (_activeSession != null)
                {
                    // A session for another game is active: complete it first.
                    CompleteActiveSessionLocked();
                }

                var name = $"{gameName} · {DateTime.Now:MMM dd · HH:mm}";
                var archiveDir = BuildArchiveDir(game, SanitizeFolderName(name));
                Directory.CreateDirectory(archiveDir);

                var session = new SessionRecord
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = name,
                    Mode = string.IsNullOrWhiteSpace(mode) ? gameName : mode,
                    StartedAtUtc = DateTime.UtcNow.ToString("O"),
                    Status = "active",
                    ArchivePath = archiveDir,
                    Notes = "Started automatically (game detected).",
                    Game = game,
                    Source = "auto"
                };

                _db.InsertSession(session);
                _activeSession = _db.GetSessionById(session.Id) ?? session;
                _pendingFiles.Clear(); _settledSourcePaths.Clear();
                _lastError = null;
                if (watchReplays)
                {
                    StartWatchingInternal();
                }
            }
        }

        NotifyStatus();
        return _activeSession;
    }

    /// <summary>Ends the active auto session for a game when the game closes. Manual sessions stay open.</summary>
    public SessionRecord? StopAutoSession(string game)
    {
        SessionRecord? stopped = null;
        lock (_sync)
        {
            if (_activeSession == null || _activeSession.Source != "auto" || _activeSession.Game != game) return null;
            StopWatchingInternal();
            _activeSession.Status = "completed";
            _activeSession.EndedAtUtc = DateTime.UtcNow.ToString("O");
            _db.UpdateSession(_activeSession);
            OrganizeSessionArchiveCore(_activeSession);
            stopped = _db.GetSessionById(_activeSession.Id) ?? _activeSession;
            stopped.RenamedReplayCount = _activeSession.RenamedReplayCount;
            _activeSession = null;
            _pendingFiles.Clear(); _settledSourcePaths.Clear();
        }

        NotifyStatus();
        return stopped;
    }

    /// <summary>
    /// Renames archived replay files and the session folder to match the session name and game.
    /// Returns the number of archived replay files that were renamed.
    /// </summary>
    public int ReorganizeSessionArchive(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return 0;
        lock (_sync)
        {
            var session = _db.GetSessionById(sessionId);
            if (session == null) return 0;
            var renamed = OrganizeSessionArchiveCore(session);
            if (_activeSession != null && string.Equals(_activeSession.Id, session.Id, StringComparison.OrdinalIgnoreCase))
            {
                _activeSession.Name = session.Name;
                _activeSession.Game = session.Game;
                _activeSession.ArchivePath = session.ArchivePath;
                _activeSession.RenamedReplayCount = renamed;
            }
            return renamed;
        }
    }

    /// <summary>
    /// Renames archived replay files and folders for every finished session so file names match session names.
    /// The active session is skipped until it ends.
    /// </summary>
    public (int Sessions, int Files) ReorganizeAllSessionArchives()
    {
        lock (_sync)
        {
            int sessionsChanged = 0;
            int filesRenamed = 0;
            foreach (var session in _db.GetSessions())
            {
                if (string.Equals(session.Status, "active", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(session.ArchivePath)) continue;
                var beforePath = session.ArchivePath;
                var renamed = OrganizeSessionArchiveCore(session);
                if (renamed > 0 || !PathEquals(beforePath, session.ArchivePath))
                {
                    sessionsChanged++;
                    filesRenamed += renamed;
                }
            }
            return (sessionsChanged, filesRenamed);
        }
    }

    private void CompleteActiveSessionLocked()
    {
        if (_activeSession == null) return;
        _activeSession.Status = "completed";
        _activeSession.EndedAtUtc = DateTime.UtcNow.ToString("O");
        _db.UpdateSession(_activeSession);
        OrganizeSessionArchiveCore(_activeSession);
        _activeSession = null;
    }

    private int OrganizeSessionArchiveCore(SessionRecord session)
    {
        lock (_archiveSync)
        {
            var currentDir = session.ArchivePath ?? string.Empty;
            var targetDir = currentDir;
            var originalDir = Directory.Exists(currentDir) ? currentDir : null;
            if (originalDir != null)
            {
                var parent = Path.GetDirectoryName(originalDir);
                var gameRoot = parent != null ? Path.GetDirectoryName(parent) : null;
                if (!string.IsNullOrWhiteSpace(parent) && !string.IsNullOrWhiteSpace(gameRoot))
                {
                    var folderName = Path.GetFileName(originalDir);
                    var prefixMatch = Regex.Match(folderName, @"^(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})_");
                    var prefix = prefixMatch.Success ? prefixMatch.Groups[1].Value : DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                    var desiredName = $"{prefix}_{SafeNameForPath(session.Name, 80)}";
                    var desiredDir = Path.Combine(gameRoot, GameFolderName(session.Game), desiredName);
                    if (!PathEquals(originalDir, desiredDir))
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(desiredDir)!);
                            var dest = Directory.Exists(desiredDir) ? UniqueDirectoryPath(desiredDir) : desiredDir;
                            Directory.Move(originalDir, dest);
                            targetDir = dest;
                        }
                        catch
                        {
                            targetDir = originalDir;
                        }
                    }
                }
            }

            if (!PathEquals(session.ArchivePath ?? string.Empty, targetDir))
            {
                session.ArchivePath = targetDir;
                _db.UpdateSession(session);
            }

            var moved = 0;
            if (!Directory.Exists(targetDir))
            {
                session.RenamedReplayCount = 0;
                return 0;
            }

            foreach (var match in _db.GetMatches(sessionId: session.Id))
            {
                if (string.IsNullOrWhiteSpace(match.ArchivedFilePath)) continue;
                var oldPath = match.ArchivedFilePath;
                var source = oldPath;
                if (!File.Exists(source) && originalDir != null && !PathEquals(originalDir, targetDir) && IsUnder(oldPath, originalDir))
                {
                    var relocated = Path.Combine(targetDir, Path.GetFileName(oldPath));
                    if (File.Exists(relocated)) source = relocated;
                }
                if (!File.Exists(source)) continue;

                var targetPath = Path.Combine(targetDir, BuildArchivedFileName(session.Name, match.GameNumber));
                if (!PathEquals(source, targetPath))
                {
                    if (File.Exists(targetPath)) targetPath = UniqueFilePath(targetPath);
                    try
                    {
                        File.Move(source, targetPath);
                        moved++;
                    }
                    catch
                    {
                        continue;
                    }
                }
                if (!PathEquals(oldPath, targetPath))
                {
                    _db.UpdateMatchArchivePath(match.Id, targetPath);
                }
            }

            session.RenamedReplayCount = moved;
            return moved;
        }
    }

    private void StartWatchingInternal()
    {
        StopWatchingInternal();
        // Replay watching only applies to sessions with no game set yet or Fortnite (.replay files).
        if (_activeSession != null && !string.IsNullOrEmpty(_activeSession.Game) && _activeSession.Game != "fortnite")
        {
            return;
        }
        var source = _settings.Current.ReplaySourceFolder;
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
        {
            _lastError = "Replay source folder was not found. Update it in Settings.";
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(source, "*.replay")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnReplayEvent;
            _watcher.Changed += OnReplayEvent;
            _watcher.Renamed += OnReplayEvent;
            _watcher.Error += (_, e) =>
            {
                _lastError = e.GetException()?.Message;
                NotifyStatus();
            };

            _pollTimer = new Timer(_ => PollPendingFiles(), null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4));
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            StopWatchingInternal();
        }
    }

    private void StopWatchingInternal()
    {
        _pollTimer?.Dispose();
        _pollTimer = null;

        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private void OnReplayEvent(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath)) return;
        lock (_sync)
        {
            if (_activeSession == null) return;
            try
            {
                if (!File.Exists(e.FullPath)) return;
                var info = new FileInfo(e.FullPath);
                _pendingFiles[e.FullPath] = (info.Length, DateTime.UtcNow);
            }
            catch
            {
                // File may be temporarily busy while Fortnite flushes it
            }
        }
    }

    private void PollPendingFiles()
    {
        List<string> ready = new();
        SessionRecord? session;
        DateTime sessionStartUtc;

        lock (_sync)
        {
            session = _activeSession;
            if (session == null) return;

            if (!DateTime.TryParse(session.StartedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out sessionStartUtc))
                sessionStartUtc = DateTime.UtcNow.AddMinutes(-5);

            // Safety catch-up scan in case FileSystemWatcher missed a flush
            var source = _settings.Current.ReplaySourceFolder;
            if (Directory.Exists(source))
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(source, "*.replay", SearchOption.TopDirectoryOnly))
                    {
                        var fi = new FileInfo(path);
                        if (fi.LastWriteTimeUtc >= sessionStartUtc.AddSeconds(-5) && !_pendingFiles.ContainsKey(path) && !_settledSourcePaths.Contains(path))
                        {
                            _pendingFiles[path] = (fi.Length, DateTime.UtcNow);
                        }
                    }
                }
                catch { }
            }

            foreach (var kvp in _pendingFiles.ToList())
            {
                var path = kvp.Key;
                if (!File.Exists(path))
                {
                    _pendingFiles.Remove(path);
                    _settledSourcePaths.Remove(path);
                    continue;
                }

                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Length == 0) continue;

                    if (fi.Length == kvp.Value.Size && (DateTime.UtcNow - kvp.Value.LastSeenUtc).TotalSeconds >= 6)
                    {
                        ready.Add(path);
                    }
                    else if (fi.Length != kvp.Value.Size)
                    {
                        _pendingFiles[path] = (fi.Length, DateTime.UtcNow);
                    }
                }
                catch
                {
                    // Still writing
                }
            }
        }

        foreach (var path in ready)
        {
            try
            {
                var header = ReplayHeaderParser.Parse(path);
                if (header.IsLive)
                {
                    // Still being actively written by Fortnite; keep waiting
                    lock (_sync) { _pendingFiles[path] = (new FileInfo(path).Length, DateTime.UtcNow); }
                    continue;
                }

                var archived = ArchiveReplayFile(path, session, out bool wasDuplicate);
                lock (_sync)
                {
                    _pendingFiles.Remove(path);
                    if (archived != null || wasDuplicate) _settledSourcePaths.Add(path);
                }

                if (archived != null && !wasDuplicate)
                {
                    _lastArchivedLabel = archived.Label;
                    _lastArchivedAtUtc = DateTime.UtcNow.ToString("O");
                    ReplayArchived?.Invoke(archived);
                    NotifyStatus();
                }
            }
            catch (IOException)
            {
                // Still held exclusively by game; retry next tick
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                lock (_sync) { _pendingFiles.Remove(path); }
                NotifyStatus();
            }
        }
    }

    /// <summary>
    /// Copies new finished replays from the replay folder into one new imported session.
    /// Files that are still being written, live replays, archived duplicates and files changed in the last 10 seconds are skipped.
    /// </summary>
    public (int Imported, string? SessionId, string? SessionName) AutoImportNewReplays()
    {
        if (!_settings.Current.AutoImportReplays) return (0, null, null);
        if (Interlocked.CompareExchange(ref _autoImportBusy, 1, 0) != 0) return (0, null, null);
        try
        {
            var candidates = ScanExistingReplays(200)
                .Where(c => !c.AlreadyArchived && !c.IsLive)
                .Where(c =>
                {
                    try { return (DateTime.UtcNow - File.GetLastWriteTimeUtc(c.FilePath)).TotalSeconds >= 10; }
                    catch { return false; }
                })
                .Select(c => c.FilePath)
                .ToList();
            if (candidates.Count == 0) return (0, null, null);
            var imported = ImportReplays(candidates, null, null, out _);
            if (imported.Count == 0) return (0, null, null);
            return (imported.Count, imported[0].SessionId, imported[0].SessionName);
        }
        finally
        {
            Interlocked.Exchange(ref _autoImportBusy, 0);
        }
    }

    public List<CandidateReplayFile> ScanExistingReplays(int limit = 60)
    {
        var source = _settings.Current.ReplaySourceFolder;
        var results = new List<CandidateReplayFile>();
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source)) return results;

        var existingHashes = _db.GetAllMatchHashes();
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(source)
                .EnumerateFiles("*.replay", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(Math.Clamp(limit, 1, 200));
        }
        catch
        {
            return results;
        }

        foreach (var fi in files)
        {
            ReplayHeaderInfo header;
            string hash;
            try
            {
                header = ReplayHeaderParser.Parse(fi.FullName);
                hash = ComputeSha256(fi.FullName);
            }
            catch
            {
                continue;
            }

            results.Add(new CandidateReplayFile
            {
                FileName = fi.Name,
                FilePath = fi.FullName,
                FileSizeBytes = fi.Length,
                RecordedAtUtc = (header.RecordedAtUtc ?? fi.CreationTimeUtc).ToString("O"),
                DurationSeconds = header.LengthInMs > 0 ? (int)Math.Round(header.LengthInMs / 1000.0) : null,
                IsEncrypted = header.IsEncrypted,
                IsLive = header.IsLive,
                Changelist = header.Changelist > 0 ? header.Changelist : null,
                FriendlyName = header.FriendlyName,
                AlreadyArchived = existingHashes.Contains(hash)
            });
        }

        return results;
    }

    private int _autoImportBusy;

    public List<MatchRecord> ImportReplays(List<string> filePaths, string? targetSessionId = null)
        => ImportReplays(filePaths, targetSessionId, null, out _);

    public List<MatchRecord> ImportReplays(List<string> filePaths, string? targetSessionId, out List<string> duplicateNames)
        => ImportReplays(filePaths, targetSessionId, null, out duplicateNames);

    public List<MatchRecord> ImportReplays(List<string> filePaths, string? targetSessionId, string? newSessionName, out List<string> duplicateNames)
    {
        duplicateNames = new List<string>();
        SessionRecord? session = !string.IsNullOrWhiteSpace(targetSessionId)
            ? _db.GetSessionById(targetSessionId)
            : null;
        if (session != null && !string.IsNullOrEmpty(session.Game) &&
            !string.Equals(session.Game, "fortnite", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a session with no game set or a Fortnite session for .replay files, or create a new imported session.");
        }

        var imported = new List<MatchRecord>();
        // Sort oldest-first so Game 1, Game 2, ... flow chronologically
        var ordered = filePaths
            .Where(File.Exists)
            .OrderBy(p => File.GetLastWriteTimeUtc(p))
            .ToList();

        if (session == null)
        {
            // Do not create an empty session or folder when every file is a duplicate or still live.
            var hasNewReplay = false;
            foreach (var path in ordered)
            {
                try
                {
                    if (ReplayHeaderParser.Parse(path).IsLive) continue;
                    if (!_db.MatchHashExists(ComputeSha256(path))) { hasNewReplay = true; break; }
                }
                catch { hasNewReplay = true; break; }
            }
            if (!hasNewReplay)
            {
                foreach (var path in ordered)
                {
                    try
                    {
                        if (ReplayHeaderParser.Parse(path).IsLive) continue;
                        if (_db.MatchHashExists(ComputeSha256(path))) duplicateNames.Add(Path.GetFileName(path));
                    }
                    catch { }
                }
                NotifyStatus();
                return imported;
            }

            // Make a finished imported session directly. The running session (if any) stays active.
            var importedName = string.IsNullOrWhiteSpace(newSessionName)
                ? $"Imported {DateTime.Now:MMM dd · HH:mm}"
                : newSessionName.Trim();
            if (importedName.Length > 80) importedName = importedName[..80].Trim();
            var archiveDir = BuildArchiveDir("fortnite", SanitizeFolderName(importedName));
            Directory.CreateDirectory(archiveDir);
            var nowIso = DateTime.UtcNow.ToString("O");
            var created = new SessionRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = importedName,
                Mode = _settings.Current.DefaultGameMode,
                StartedAtUtc = nowIso,
                EndedAtUtc = nowIso,
                Status = "completed",
                ArchivePath = archiveDir,
                Notes = "Imported from the replay folder (read-only copy).",
                Game = "fortnite",
                Source = "import"
            };
            _db.InsertSession(created);
            session = _db.GetSessionById(created.Id) ?? created;
        }

        foreach (var path in ordered)
        {
            // Replays that Fortnite is still writing cannot be archived safely yet.
            try
            {
                if (ReplayHeaderParser.Parse(path).IsLive) continue;
            }
            catch { /* unreadable header: let ArchiveReplayFile handle it */ }
            var record = ArchiveReplayFile(path, session, out bool wasDuplicate);
            if (wasDuplicate)
            {
                duplicateNames.Add(Path.GetFileName(path));
                continue;
            }
            if (record != null)
            {
                imported.Add(record);
                _lastArchivedLabel = record.Label;
                _lastArchivedAtUtc = DateTime.UtcNow.ToString("O");
                ReplayArchived?.Invoke(record);
            }
        }

        NotifyStatus();
        return imported;
    }

    private MatchRecord? ArchiveReplayFile(string sourcePath, SessionRecord session, out bool wasDuplicate)
    {
        lock (_archiveSync)
        {
            return ArchiveReplayFileCore(sourcePath, session, out wasDuplicate);
        }
    }

    private MatchRecord? ArchiveReplayFileCore(string sourcePath, SessionRecord session, out bool wasDuplicate)
    {
        wasDuplicate = false;
        var hash = ComputeSha256(sourcePath);
        if (_db.MatchHashExists(hash))
        {
            wasDuplicate = true;
            return null;
        }

        var fi = new FileInfo(sourcePath);
        var header = ReplayHeaderParser.Parse(sourcePath);
        var gameNumber = _db.GetNextGameNumber(session.Id);
        var label = $"Game {gameNumber}";

        var archiveDir = string.IsNullOrWhiteSpace(session.ArchivePath)
            ? Path.Combine(_settings.Current.ArchiveFolder, GameFolderName(session.Game), SanitizeFolderName(session.Name))
            : session.ArchivePath;
        Directory.CreateDirectory(archiveDir);

        var safeOrigName = Path.GetFileName(sourcePath);
        // Active sessions keep simple working names; once a session is finished its replays take the session name.
        var destName = string.Equals(session.Status, "completed", StringComparison.OrdinalIgnoreCase)
            ? BuildArchivedFileName(session.Name, gameNumber)
            : $"Game {gameNumber:D2} - {safeOrigName}";
        var destPath = Path.Combine(archiveDir, destName);
        if (File.Exists(destPath)) destPath = UniqueFilePath(destPath);

        // Read-only stream copy to atomic .part file, then rename — the original replay is never modified or deleted
        var partPath = destPath + ".part";
        using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            src.CopyTo(dst);
        }
        File.Move(partPath, destPath, overwrite: true);

        var record = new MatchRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            SessionId = session.Id,
            SessionName = session.Name,
            TournamentId = session.TournamentId,
            TournamentName = session.TournamentName,
            GameNumber = gameNumber,
            Label = label,
            OriginalFileName = safeOrigName,
            OriginalFilePath = sourcePath,
            ArchivedFilePath = destPath,
            FileHash = hash,
            FileSizeBytes = fi.Length,
            RecordedAtUtc = (header.RecordedAtUtc ?? fi.CreationTimeUtc).ToString("O"),
            DurationSeconds = header.LengthInMs > 0 ? (int)Math.Round(header.LengthInMs / 1000.0) : null,
            Changelist = header.Changelist > 0 ? header.Changelist : null,
            IsEncrypted = header.IsEncrypted || !header.IsValid,
            Mode = session.Mode,
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        };

        _db.InsertMatch(record);
        var list = new List<MatchRecord> { record };
        _tournaments.ApplyPointsToMatches(list);
        return list[0];
    }

    private static string ComputeSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = SHA256.Create();
        var hashBytes = sha.ComputeHash(fs);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private string BuildArchiveDir(string game, string safeName)
        => Path.Combine(_settings.Current.ArchiveFolder, GameFolderName(game), $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{safeName}");

    private static string GameFolderName(string? game) => (game ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "" or "general" => "General",
        "fortnite" => "Fortnite",
        "valorant" => "Valorant",
        "cs2" => "Counter-Strike 2",
        "lol" => "League of Legends",
        "dota2" => "Dota 2",
        "pubg" => "PUBG",
        "rocketleague" => "Rocket League",
        _ => SanitizeFolderName(string.IsNullOrWhiteSpace(game) ? "Other" : game)
    };

    private static string BuildArchivedFileName(string sessionName, int gameNumber) =>
        $"{SafeNameForPath(sessionName, 70)} - Game {Math.Max(1, gameNumber):D2}.replay";

    private static string SanitizeFolderName(string name) => SafeNameForPath(name, 90);

    private static string SafeNameForPath(string? name, int maxLength)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? string.Empty).Trim()
            .Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch)
            .ToArray());
        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        if (cleaned.Length > maxLength) cleaned = cleaned[..maxLength].Trim().TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "Session" : cleaned;
    }

    private static bool PathEquals(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        try
        {
            var fa = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(fa, fb, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsUnder(string path, string directory)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string UniqueFilePath(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name} ({Guid.NewGuid():N}){ext}");
    }

    private static string UniqueDirectoryPath(string path)
    {
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{path} ({i})";
            if (!Directory.Exists(candidate)) return candidate;
        }
        return $"{path} ({Guid.NewGuid():N})";
    }

    private void NotifyStatus() => StatusChanged?.Invoke(GetStatus());

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatchingInternal();
    }
}
