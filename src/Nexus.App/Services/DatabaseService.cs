using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed partial class DatabaseService
{
    private readonly string _dbPath;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string DataDirectory { get; }
    public string DatabasePath => _dbPath;
    // NEXUS_DATA_DIR lets UI smoke tests run against a temporary data folder without touching real user data.
    public static string DefaultDataDirectory => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUS_DATA_DIR"))
        ? Environment.GetEnvironmentVariable("NEXUS_DATA_DIR")!
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NEXUS");

    public DatabaseService(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? DefaultDataDirectory : dataDirectory;
        Directory.CreateDirectory(DataDirectory);
        _dbPath = Path.Combine(DataDirectory, "nexus.db");
        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath};Cache=Shared");
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS tournaments (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    format TEXT NOT NULL,
                    region TEXT NOT NULL,
                    event_date TEXT NOT NULL,
                    status TEXT NOT NULL,
                    notes TEXT NOT NULL DEFAULT '',
                    scoring_json TEXT NOT NULL,
                    created_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sessions (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    mode TEXT NOT NULL DEFAULT '',
                    tournament_id TEXT NULL,
                    started_at_utc TEXT NOT NULL,
                    ended_at_utc TEXT NULL,
                    status TEXT NOT NULL,
                    archive_path TEXT NOT NULL,
                    notes TEXT NOT NULL DEFAULT '',
                    game TEXT NOT NULL DEFAULT '',
                    source TEXT NOT NULL DEFAULT 'manual',
                    FOREIGN KEY (tournament_id) REFERENCES tournaments(id) ON DELETE SET NULL
                );

                CREATE TABLE IF NOT EXISTS matches (
                    id TEXT PRIMARY KEY,
                    session_id TEXT NULL,
                    tournament_id TEXT NULL,
                    game_number INTEGER NOT NULL,
                    label TEXT NOT NULL,
                    original_file_name TEXT NOT NULL,
                    original_file_path TEXT NOT NULL,
                    archived_file_path TEXT NOT NULL,
                    file_hash TEXT NOT NULL,
                    file_size_bytes INTEGER NOT NULL,
                    recorded_at_utc TEXT NOT NULL,
                    duration_seconds INTEGER NULL,
                    changelist INTEGER NULL,
                    is_encrypted INTEGER NOT NULL DEFAULT 1,
                    mode TEXT NOT NULL DEFAULT '',
                    placement INTEGER NULL,
                    eliminations INTEGER NULL,
                    deaths INTEGER NULL,
                    assists INTEGER NULL,
                    damage_dealt INTEGER NULL,
                    damage_taken INTEGER NULL,
                    drop_spot TEXT NOT NULL DEFAULT '',
                    tags TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    created_at_utc TEXT NOT NULL,
                    FOREIGN KEY (session_id) REFERENCES sessions(id) ON DELETE SET NULL,
                    FOREIGN KEY (tournament_id) REFERENCES tournaments(id) ON DELETE SET NULL
                );

                CREATE INDEX IF NOT EXISTS idx_matches_hash ON matches(file_hash);
                CREATE INDEX IF NOT EXISTS idx_matches_session ON matches(session_id);
                CREATE INDEX IF NOT EXISTS idx_matches_tournament ON matches(tournament_id);
                CREATE INDEX IF NOT EXISTS idx_matches_recorded ON matches(recorded_at_utc DESC);

                CREATE TABLE IF NOT EXISTS clips (
                    id TEXT PRIMARY KEY,
                    file_name TEXT NOT NULL,
                    file_path TEXT NOT NULL UNIQUE,
                    folder_group TEXT NOT NULL,
                    source_root TEXT NOT NULL,
                    file_size_bytes INTEGER NOT NULL,
                    created_at_utc TEXT NOT NULL,
                    modified_at_utc TEXT NOT NULL,
                    match_id TEXT NULL,
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    tags TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    FOREIGN KEY (match_id) REFERENCES matches(id) ON DELETE SET NULL
                );

                CREATE INDEX IF NOT EXISTS idx_clips_match ON clips(match_id);

                -- Clips the user removed from the index; files are untouched and rescans skip these paths.
                CREATE TABLE IF NOT EXISTS clip_index_exclusions (
                    file_path TEXT PRIMARY KEY,
                    file_name TEXT NOT NULL DEFAULT '',
                    folder_group TEXT NOT NULL DEFAULT '',
                    excluded_at_utc TEXT NOT NULL
                );

                DROP TABLE IF EXISTS external_tools;

                CREATE TABLE IF NOT EXISTS tracking_config (
                    game TEXT PRIMARY KEY,
                    enabled INTEGER NOT NULL DEFAULT 0,
                    config_json TEXT NOT NULL DEFAULT '{}',
                    secret_dpapi TEXT NOT NULL DEFAULT '',
                    updated_at_utc TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS tracked_matches (
                    id TEXT PRIMARY KEY,
                    game TEXT NOT NULL,
                    external_id TEXT NOT NULL,
                    session_id TEXT NULL,
                    mode TEXT NOT NULL DEFAULT '',
                    map TEXT NOT NULL DEFAULT '',
                    agent TEXT NOT NULL DEFAULT '',
                    kills INTEGER NULL,
                    deaths INTEGER NULL,
                    assists INTEGER NULL,
                    damage INTEGER NULL,
                    placement INTEGER NULL,
                    score INTEGER NULL,
                    win INTEGER NULL,
                    duration_seconds INTEGER NULL,
                    started_at_utc TEXT NOT NULL,
                    ended_at_utc TEXT NULL,
                    source TEXT NOT NULL DEFAULT 'auto',
                    label TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    corrected INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL,
                    extra_json TEXT NOT NULL DEFAULT '{}',
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    UNIQUE(game, external_id)
                );

                CREATE INDEX IF NOT EXISTS idx_tracked_game_started ON tracked_matches(game, started_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_tracked_session ON tracked_matches(session_id);

                CREATE TABLE IF NOT EXISTS tracked_pending (
                    game TEXT NOT NULL,
                    external_id TEXT NOT NULL,
                    reason TEXT NOT NULL DEFAULT '',
                    attempts INTEGER NOT NULL DEFAULT 0,
                    next_try_utc TEXT NOT NULL,
                    payload_json TEXT NOT NULL DEFAULT '',
                    created_at_utc TEXT NOT NULL,
                    PRIMARY KEY (game, external_id)
                );

                CREATE TABLE IF NOT EXISTS deleted_items (
                    id TEXT PRIMARY KEY,
                    kind TEXT NOT NULL,
                    label TEXT NOT NULL DEFAULT '',
                    payload_json TEXT NOT NULL,
                    deleted_at_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_deleted_at ON deleted_items(deleted_at_utc DESC);
                """;
            cmd.ExecuteNonQuery();

            // Non-destructive migration for databases created before auto tracking.
            EnsureColumn(conn, "sessions", "game", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "sessions", "source", "TEXT NOT NULL DEFAULT 'manual'");
            EnsureColumn(conn, "tracked_matches", "extra_json", "TEXT NOT NULL DEFAULT '{}'");
            EnsureColumn(conn, "tracked_matches", "is_favorite", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(conn, "matches", "deaths", "INTEGER NULL");
            EnsureColumn(conn, "clips", "session_id", "TEXT NULL");
            EnsureColumn(conn, "clips", "tracked_match_id", "TEXT NULL");
            EnsureColumn(conn, "clips", "link_excluded", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(conn, "clips", "recorded_at_utc", "TEXT NULL");
            EnsureColumn(conn, "clips", "duration_seconds", "INTEGER NULL");
            EnsureColumn(conn, "clips", "recorded_time_source", "TEXT NULL");
            EnsureColumn(conn, "clips", "content_hash", "TEXT NULL");
            EnsureColumn(conn, "clips", "inspected_utc", "TEXT NULL");
            EnsureColumn(conn, "clips", "link_source", "TEXT NULL");
            EnsureColumn(conn, "clips", "needs_review", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(conn, "clips", "review_reason", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "clips", "title", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "clip_index_exclusions", "file_name", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "clip_index_exclusions", "folder_group", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "matches", "timing_mismatch_seconds", "INTEGER NULL");
            EnsureClipIndexSchema(conn);
            using (var clipIndexes = conn.CreateCommand())
            {
                clipIndexes.CommandText = "CREATE INDEX IF NOT EXISTS idx_clips_session ON clips(session_id); CREATE INDEX IF NOT EXISTS idx_clips_tracked ON clips(tracked_match_id); CREATE INDEX IF NOT EXISTS idx_clips_content_hash ON clips(content_hash);";
                clipIndexes.ExecuteNonQuery();
            }
            using (var backfill = conn.CreateCommand())
            {
                // Old archive rows have no deaths. A battle royale match the player did not win ends in a death.
                backfill.CommandText = "UPDATE matches SET deaths = CASE WHEN placement = 1 THEN 0 WHEN placement > 1 THEN 1 ELSE NULL END WHERE deaths IS NULL AND placement IS NOT NULL";
                backfill.ExecuteNonQuery();
            }
        }
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table})";
            using var r = check.ExecuteReader();
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    public string? GetSetting(string key)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO settings (key, value) VALUES ($k, $v)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteSetting(string key)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM settings WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.ExecuteNonQuery();
        }
    }

    public void BackupDatabase(string destinationPath)
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
            using var src = OpenConnection();
            using var dest = new SqliteConnection($"Data Source={destinationPath};Pooling=False");
            dest.Open();
            src.BackupDatabase(dest);
            // Store backups as a single self-contained file (no -wal/-shm sidecars).
            using (var mode = dest.CreateCommand())
            {
                mode.CommandText = "PRAGMA journal_mode=DELETE;";
                mode.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>Re-opens the database file after a whole-file restore: ensures schema/migrations and resets pools.</summary>
    public void ReinitializeAfterRestore()
    {
        lock (_lock)
        {
            SqliteConnection.ClearAllPools();
            InitializeSchema();
            try
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                cmd.ExecuteNonQuery();
            }
            catch { }
        }
    }

    /// <summary>Checks whether a file is a healthy NEXUS SQLite database (used before import/restore).</summary>
    public static (bool ok, string message) ValidateDatabaseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return (false, "Backup file not found.");
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length == 0) return (false, "The file is empty.");
            using var conn = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            conn.Open();
            string? result;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA integrity_check";
                result = cmd.ExecuteScalar() as string;
            }
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                return (false, $"Integrity check failed: {result ?? "unknown error"}");

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                using var r = cmd.ExecuteReader();
                while (r.Read()) tables.Add(r.GetString(0));
            }
            foreach (var required in new[] { "settings", "sessions", "matches", "tournaments" })
            {
                if (!tables.Contains(required))
                    return (false, $"Not a NEXUS backup: missing table '{required}'.");
            }
            return (true, "The file is a valid NEXUS database.");
        }
        catch (Exception ex)
        {
            return (false, "Not a readable SQLite database: " + ex.Message);
        }
    }

    /// <summary>Renames an unreadable database and restores the newest valid backup (called at startup only).</summary>
    public static bool TryRecoverCorruptDatabase(string dataDirectory, out string message)
    {
        message = string.Empty;
        try
        {
            var dbPath = Path.Combine(dataDirectory, "nexus.db");
            var backupDir = Path.Combine(dataDirectory, "backups");
            if (!Directory.Exists(backupDir))
            {
                message = "No backup folder exists yet.";
                return false;
            }
            var candidates = Directory.GetFiles(backupDir, "nexus-*.db")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
            foreach (var candidate in candidates)
            {
                if (!ValidateDatabaseFile(candidate).ok) continue;
                if (File.Exists(dbPath))
                {
                    var corruptPath = Path.Combine(dataDirectory, $"nexus-corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                    File.Copy(dbPath, corruptPath, overwrite: true);
                    try { File.Delete(dbPath + "-wal"); } catch { }
                    try { File.Delete(dbPath + "-shm"); } catch { }
                }
                File.Copy(candidate, dbPath, overwrite: true);
                try { if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal"); } catch { }
                try { if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm"); } catch { }
                message = $"The database was unreadable. Restored backup '{Path.GetFileName(candidate)}'. The old file was kept as nexus-corrupt-*.db.";
                return true;
            }
            message = "No valid backup was found for automatic recovery.";
            return false;
        }
        catch (Exception ex)
        {
            message = "Automatic recovery failed: " + ex.Message;
            return false;
        }
    }

    // ---------- Tournaments ----------

    public List<TournamentRecord> GetTournaments()
    {
        lock (_lock)
        {
            var list = new List<TournamentRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, format, region, event_date, status, notes, scoring_json, created_at_utc
                FROM tournaments
                ORDER BY event_date DESC, created_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TournamentRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    Format = r.GetString(2),
                    Region = r.GetString(3),
                    EventDate = r.GetString(4),
                    Status = r.GetString(5),
                    Notes = r.GetString(6),
                    Scoring = DeserializeScoring(r.GetString(7)),
                    CreatedAtUtc = r.GetString(8)
                });
            }
            return list;
        }
    }

    public TournamentRecord? GetTournamentById(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, format, region, event_date, status, notes, scoring_json, created_at_utc
                FROM tournaments WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new TournamentRecord
            {
                Id = r.GetString(0),
                Name = r.GetString(1),
                Format = r.GetString(2),
                Region = r.GetString(3),
                EventDate = r.GetString(4),
                Status = r.GetString(5),
                Notes = r.GetString(6),
                Scoring = DeserializeScoring(r.GetString(7)),
                CreatedAtUtc = r.GetString(8)
            };
        }
    }

    public void UpsertTournament(TournamentRecord t)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tournaments (id, name, format, region, event_date, status, notes, scoring_json, created_at_utc)
                VALUES ($id, $name, $format, $region, $date, $status, $notes, $scoring, $created)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    format = excluded.format,
                    region = excluded.region,
                    event_date = excluded.event_date,
                    status = excluded.status,
                    notes = excluded.notes,
                    scoring_json = excluded.scoring_json
                """;
            cmd.Parameters.AddWithValue("$id", t.Id);
            cmd.Parameters.AddWithValue("$name", t.Name);
            cmd.Parameters.AddWithValue("$format", t.Format);
            cmd.Parameters.AddWithValue("$region", t.Region);
            cmd.Parameters.AddWithValue("$date", t.EventDate);
            cmd.Parameters.AddWithValue("$status", t.Status);
            cmd.Parameters.AddWithValue("$notes", t.Notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$scoring", JsonSerializer.Serialize(t.Scoring, JsonOpts));
            cmd.Parameters.AddWithValue("$created", t.CreatedAtUtc);
            cmd.ExecuteNonQuery();
        }
    }

    public string? DeleteTournament(string id)
    {
        lock (_lock)
        {
            var t = GetTournamentById(id);
            if (t == null) return null;
            var matchIds = GetMatches(tournamentId: id).Select(m => m.Id).ToList();
            var sessionIds = GetSessions().Where(s => s.TournamentId == id).Select(s => s.Id).ToList();
            var payload = JsonSerializer.Serialize(new TournamentUndoPayload { Tournament = t, MatchIds = matchIds, SessionIds = sessionIds }, JsonOpts);
            var undoId = InsertDeletedRow("tournament", t.Name, payload);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tournaments WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            return undoId;
        }
    }

    /// <summary>Tracked matches that belong to a session, used for tournament scoring across all games.</summary>
    public List<TrackedMatch> GetTrackedMatchesForScoring()
    {
        lock (_lock)
        {
            var list = new List<TrackedMatch>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, game, external_id, session_id, kills, placement, win, started_at_utc
                FROM tracked_matches
                WHERE session_id IS NOT NULL AND session_id <> ''
                ORDER BY started_at_utc ASC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TrackedMatch
                {
                    Id = r.GetString(0),
                    Game = r.GetString(1),
                    ExternalId = r.GetString(2),
                    SessionId = r.IsDBNull(3) ? null : r.GetString(3),
                    Kills = r.IsDBNull(4) ? null : r.GetInt32(4),
                    Placement = r.IsDBNull(5) ? null : r.GetInt32(5),
                    Win = r.IsDBNull(6) ? null : r.GetInt32(6) != 0,
                    StartedAtUtc = r.GetString(7)
                });
            }
            return list;
        }
    }

    // ---------- Sessions ----------

    public List<SessionRecord> GetSessions()
    {
        lock (_lock)
        {
            var list = new List<SessionRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.name, s.mode, s.tournament_id, t.name, s.started_at_utc, s.ended_at_utc,
                       s.status, s.archive_path, s.notes,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COALESCE(SUM(tm.kills), 0) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id AND tm.win = 1
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS wins,
                       s.game, s.source
                FROM sessions s
                LEFT JOIN tournaments t ON t.id = s.tournament_id
                ORDER BY s.started_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(ReadSession(r));
            }
            return list;
        }
    }

    public SessionRecord? GetActiveSession()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.name, s.mode, s.tournament_id, t.name, s.started_at_utc, s.ended_at_utc,
                       s.status, s.archive_path, s.notes,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COALESCE(SUM(tm.kills), 0) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id AND tm.win = 1
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS wins,
                       s.game, s.source
                FROM sessions s
                LEFT JOIN tournaments t ON t.id = s.tournament_id
                WHERE s.status = 'active'
                ORDER BY s.started_at_utc DESC
                LIMIT 1
                """;
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadSession(r) : null;
        }
    }

    public SessionRecord? GetSessionById(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.name, s.mode, s.tournament_id, t.name, s.started_at_utc, s.ended_at_utc,
                       s.status, s.archive_path, s.notes,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id)
                         + (SELECT COALESCE(SUM(tm.kills), 0) FROM tracked_matches tm WHERE tm.session_id = s.id
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1)
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id AND tm.win = 1
                              AND NOT EXISTS (SELECT 1 FROM matches m2 WHERE m2.session_id = s.id AND m2.file_hash = tm.external_id)) AS wins,
                       s.game, s.source
                FROM sessions s
                LEFT JOIN tournaments t ON t.id = s.tournament_id
                WHERE s.id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadSession(r) : null;
        }
    }

    private static SessionRecord ReadSession(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Mode = r.GetString(2),
        TournamentId = r.IsDBNull(3) ? null : r.GetString(3),
        TournamentName = r.IsDBNull(4) ? null : r.GetString(4),
        StartedAtUtc = r.GetString(5),
        EndedAtUtc = r.IsDBNull(6) ? null : r.GetString(6),
        Status = r.GetString(7),
        ArchivePath = r.GetString(8),
        Notes = r.GetString(9),
        MatchCount = r.GetInt32(10),
        TotalElims = r.GetInt32(11),
        Wins = r.GetInt32(12),
        Game = r.GetString(13),
        Source = r.GetString(14)
    };

    public void InsertSession(SessionRecord s)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, name, mode, tournament_id, started_at_utc, ended_at_utc, status, archive_path, notes, game, source)
                VALUES ($id, $name, $mode, $tid, $started, $ended, $status, $archive, $notes, $game, $source)
                """;
            cmd.Parameters.AddWithValue("$game", s.Game ?? string.Empty);
            cmd.Parameters.AddWithValue("$source", string.IsNullOrWhiteSpace(s.Source) ? "manual" : s.Source);
            cmd.Parameters.AddWithValue("$id", s.Id);
            cmd.Parameters.AddWithValue("$name", s.Name);
            cmd.Parameters.AddWithValue("$mode", s.Mode ?? string.Empty);
            cmd.Parameters.AddWithValue("$tid", (object?)s.TournamentId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$started", s.StartedAtUtc);
            cmd.Parameters.AddWithValue("$ended", (object?)s.EndedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", s.Status);
            cmd.Parameters.AddWithValue("$archive", s.ArchivePath);
            cmd.Parameters.AddWithValue("$notes", s.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateSession(SessionRecord s)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions SET
                    name = $name,
                    mode = $mode,
                    tournament_id = $tid,
                    ended_at_utc = $ended,
                    status = $status,
                    archive_path = $archive,
                    notes = $notes,
                    game = $game,
                    source = $source
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$game", s.Game ?? string.Empty);
            cmd.Parameters.AddWithValue("$source", string.IsNullOrWhiteSpace(s.Source) ? "manual" : s.Source);
            cmd.Parameters.AddWithValue("$id", s.Id);
            cmd.Parameters.AddWithValue("$name", s.Name);
            cmd.Parameters.AddWithValue("$mode", s.Mode ?? string.Empty);
            cmd.Parameters.AddWithValue("$tid", (object?)s.TournamentId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ended", (object?)s.EndedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", s.Status);
            cmd.Parameters.AddWithValue("$archive", s.ArchivePath ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", s.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Stores the exact replay start time and length read from the replay header.</summary>
    public void UpdateMatchTiming(string id, string recordedAtUtc, int? durationSeconds)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE matches SET recorded_at_utc = $rec, duration_seconds = $dur WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$rec", recordedAtUtc);
            cmd.Parameters.AddWithValue("$dur", (object?)durationSeconds ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetMatchTimingMismatch(string id, int? mismatchSeconds)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE matches SET timing_mismatch_seconds = $m WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$m", (object?)mismatchSeconds ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public List<MatchTimingRow> GetMatchTimingRows()
    {
        lock (_lock)
        {
            var list = new List<MatchTimingRow>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.label, m.session_id, COALESCE(s.name, ''), m.archived_file_path, m.original_file_path,
                       m.recorded_at_utc, m.duration_seconds, m.timing_mismatch_seconds
                FROM matches m
                LEFT JOIN sessions s ON s.id = m.session_id
                ORDER BY m.recorded_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MatchTimingRow
                {
                    Id = r.GetString(0),
                    Label = r.GetString(1),
                    SessionId = r.IsDBNull(2) ? null : r.GetString(2),
                    SessionName = r.GetString(3),
                    ArchivedFilePath = r.GetString(4),
                    OriginalFilePath = r.GetString(5),
                    RecordedAtUtc = r.GetString(6),
                    DurationSeconds = r.IsDBNull(7) ? null : r.GetInt32(7),
                    TimingMismatchSeconds = r.IsDBNull(8) ? null : r.GetInt32(8)
                });
            }
            return list;
        }
    }

    public void UpdateMatchArchivePath(string id, string archivedFilePath)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE matches SET archived_file_path = $apath WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$apath", archivedFilePath ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Points a match entry at a moved replay file and updates its size and hash.</summary>
    public void RelinkMatchArchive(string id, string archivedFilePath, long fileSizeBytes, string fileHash)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE matches SET archived_file_path = $apath, file_size_bytes = $size, file_hash = $hash WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$apath", archivedFilePath ?? string.Empty);
            cmd.Parameters.AddWithValue("$size", fileSizeBytes);
            cmd.Parameters.AddWithValue("$hash", fileHash ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public string? DeleteSession(string id, bool recordUndo = true)
    {
        lock (_lock)
        {
            string? undoId = null;
            var session = GetSessionById(id);
            if (session == null) return null;
            var matches = GetMatches(sessionId: id);
            var tracked = GetTrackedMatchesForSession(id);
            if (recordUndo)
            {
                var payload = JsonSerializer.Serialize(new SessionUndoPayload
                {
                    Session = session,
                    MatchIds = matches.Select(m => m.Id).ToList(),
                    Matches = matches,
                    TrackedMatches = tracked,
                    Clips = ReadClipLinksForSession(id)
                }, JsonOpts);
                undoId = InsertDeletedRow("session", session.Name, payload);
            }
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using (var delMatches = conn.CreateCommand())
            {
                delMatches.Transaction = tx;
                delMatches.CommandText = "DELETE FROM matches WHERE session_id = $id";
                delMatches.Parameters.AddWithValue("$id", id);
                delMatches.ExecuteNonQuery();
            }
            using (var delTracked = conn.CreateCommand())
            {
                delTracked.Transaction = tx;
                delTracked.CommandText = "DELETE FROM tracked_matches WHERE session_id = $id";
                delTracked.Parameters.AddWithValue("$id", id);
                delTracked.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM sessions WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return undoId;
        }
    }

    private List<TrackedMatch> GetTrackedMatchesForSession(string sessionId)
    {
        var list = new List<TrackedMatch>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
                   placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json
            FROM tracked_matches WHERE session_id = $sid
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new TrackedMatch
            {
                Id = r.GetString(0),
                Game = r.GetString(1),
                ExternalId = r.GetString(2),
                SessionId = r.IsDBNull(3) ? null : r.GetString(3),
                Mode = r.GetString(4),
                Map = r.GetString(5),
                Agent = r.GetString(6),
                Kills = r.IsDBNull(7) ? null : r.GetInt32(7),
                Deaths = r.IsDBNull(8) ? null : r.GetInt32(8),
                Assists = r.IsDBNull(9) ? null : r.GetInt32(9),
                Damage = r.IsDBNull(10) ? null : r.GetInt32(10),
                Placement = r.IsDBNull(11) ? null : r.GetInt32(11),
                Score = r.IsDBNull(12) ? null : r.GetInt32(12),
                Win = r.IsDBNull(13) ? null : r.GetInt32(13) != 0,
                DurationSeconds = r.IsDBNull(14) ? null : r.GetInt32(14),
                StartedAtUtc = r.GetString(15),
                EndedAtUtc = r.IsDBNull(16) ? null : r.GetString(16),
                Source = r.GetString(17),
                Label = r.GetString(18),
                Notes = r.GetString(19),
                Corrected = r.GetInt32(20) != 0,
                CreatedAtUtc = r.GetString(21),
                Extra = ParseExtraJson(r.IsDBNull(22) ? null : r.GetString(22))
            });
        }
        return list;
    }

    public int GetNextGameNumber(string sessionId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(game_number), 0) + 1 FROM matches WHERE session_id = $sid";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    // ---------- Matches ----------

    public bool MatchHashExists(string fileHash)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM matches WHERE file_hash = $h LIMIT 1";
            cmd.Parameters.AddWithValue("$h", fileHash);
            return cmd.ExecuteScalar() != null;
        }
    }

    public List<MatchRecord> GetMatches(string? sessionId = null, string? tournamentId = null)
    {
        lock (_lock)
        {
            var list = new List<MatchRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var clauses = new List<string>();
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                clauses.Add("m.session_id = $sid");
                cmd.Parameters.AddWithValue("$sid", sessionId);
            }
            if (!string.IsNullOrWhiteSpace(tournamentId))
            {
                clauses.Add("m.tournament_id = $tid");
                cmd.Parameters.AddWithValue("$tid", tournamentId);
            }
            var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
            cmd.CommandText = $"""
                SELECT m.id, m.session_id, s.name, m.tournament_id, t.name, m.game_number, m.label,
                       m.original_file_name, m.original_file_path, m.archived_file_path, m.file_hash,
                       m.file_size_bytes, m.recorded_at_utc, m.duration_seconds, m.changelist,
                       m.is_encrypted, m.mode, m.placement, m.eliminations, m.assists, m.deaths,
                       m.damage_dealt, m.damage_taken, m.drop_spot, m.tags, m.notes, m.created_at_utc,
                       (SELECT COUNT(*) FROM clips c WHERE c.match_id = m.id) AS clip_count,
                       m.timing_mismatch_seconds
                FROM matches m
                LEFT JOIN sessions s ON s.id = m.session_id
                LEFT JOIN tournaments t ON t.id = m.tournament_id
                {where}
                ORDER BY m.recorded_at_utc DESC, m.game_number DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(ReadMatch(r));
            }
            return list;
        }
    }

    public MatchRecord? GetMatchById(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.session_id, s.name, m.tournament_id, t.name, m.game_number, m.label,
                       m.original_file_name, m.original_file_path, m.archived_file_path, m.file_hash,
                       m.file_size_bytes, m.recorded_at_utc, m.duration_seconds, m.changelist,
                       m.is_encrypted, m.mode, m.placement, m.eliminations, m.assists, m.deaths,
                       m.damage_dealt, m.damage_taken, m.drop_spot, m.tags, m.notes, m.created_at_utc,
                       (SELECT COUNT(*) FROM clips c WHERE c.match_id = m.id) AS clip_count,
                       m.timing_mismatch_seconds
                FROM matches m
                LEFT JOIN sessions s ON s.id = m.session_id
                LEFT JOIN tournaments t ON t.id = m.tournament_id
                WHERE m.id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadMatch(r) : null;
        }
    }

    private static MatchRecord ReadMatch(SqliteDataReader r)
    {
        int? placement = r.IsDBNull(17) ? null : r.GetInt32(17);
        int? elims = r.IsDBNull(18) ? null : r.GetInt32(18);
        return new MatchRecord
        {
            Id = r.GetString(0),
            SessionId = r.IsDBNull(1) ? null : r.GetString(1),
            SessionName = r.IsDBNull(2) ? null : r.GetString(2),
            TournamentId = r.IsDBNull(3) ? null : r.GetString(3),
            TournamentName = r.IsDBNull(4) ? null : r.GetString(4),
            GameNumber = r.GetInt32(5),
            Label = r.GetString(6),
            OriginalFileName = r.GetString(7),
            OriginalFilePath = r.GetString(8),
            ArchivedFilePath = r.GetString(9),
            FileHash = r.GetString(10),
            FileSizeBytes = r.GetInt64(11),
            RecordedAtUtc = r.GetString(12),
            DurationSeconds = r.IsDBNull(13) ? null : r.GetInt32(13),
            Changelist = r.IsDBNull(14) ? null : (uint)r.GetInt64(14),
            IsEncrypted = r.GetInt32(15) != 0,
            Mode = r.GetString(16),
            Placement = placement,
            Eliminations = elims,
            Assists = r.IsDBNull(19) ? null : r.GetInt32(19),
            Deaths = r.IsDBNull(20) ? null : r.GetInt32(20),
            DamageDealt = r.IsDBNull(21) ? null : r.GetInt32(21),
            DamageTaken = r.IsDBNull(22) ? null : r.GetInt32(22),
            DropSpot = r.GetString(23),
            Tags = r.GetString(24),
            Notes = r.GetString(25),
            CreatedAtUtc = r.GetString(26),
            ClipCount = r.GetInt32(27),
            TimingMismatchSeconds = r.IsDBNull(28) ? null : r.GetInt32(28),
            StatsComplete = placement.HasValue && elims.HasValue
        };
    }

    public void InsertMatch(MatchRecord m)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO matches (
                    id, session_id, tournament_id, game_number, label,
                    original_file_name, original_file_path, archived_file_path, file_hash,
                    file_size_bytes, recorded_at_utc, duration_seconds, changelist, is_encrypted,
                    mode, placement, eliminations, assists, deaths, damage_dealt, damage_taken,
                    drop_spot, tags, notes, created_at_utc
                ) VALUES (
                    $id, $sid, $tid, $gnum, $label,
                    $oname, $opath, $apath, $hash,
                    $size, $rec, $dur, $cl, $enc,
                    $mode, $place, $elims, $assists, $deaths, $dmgD, $dmgT,
                    $drop, $tags, $notes, $created
                )
                """;
            cmd.Parameters.AddWithValue("$id", m.Id);
            cmd.Parameters.AddWithValue("$sid", (object?)m.SessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tid", (object?)m.TournamentId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$gnum", m.GameNumber);
            cmd.Parameters.AddWithValue("$label", m.Label);
            cmd.Parameters.AddWithValue("$oname", m.OriginalFileName);
            cmd.Parameters.AddWithValue("$opath", m.OriginalFilePath);
            cmd.Parameters.AddWithValue("$apath", m.ArchivedFilePath);
            cmd.Parameters.AddWithValue("$hash", m.FileHash);
            cmd.Parameters.AddWithValue("$size", m.FileSizeBytes);
            cmd.Parameters.AddWithValue("$rec", m.RecordedAtUtc);
            cmd.Parameters.AddWithValue("$dur", (object?)m.DurationSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cl", m.Changelist.HasValue ? (long)m.Changelist.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$enc", m.IsEncrypted ? 1 : 0);
            cmd.Parameters.AddWithValue("$mode", m.Mode ?? string.Empty);
            cmd.Parameters.AddWithValue("$place", (object?)m.Placement ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$elims", (object?)m.Eliminations ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$assists", (object?)m.Assists ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$deaths", (object?)m.Deaths ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dmgD", (object?)m.DamageDealt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dmgT", (object?)m.DamageTaken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$drop", m.DropSpot ?? string.Empty);
            cmd.Parameters.AddWithValue("$tags", m.Tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", m.Notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$created", m.CreatedAtUtc);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateMatchStats(MatchRecord m)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE matches SET
                    label = $label,
                    tournament_id = $tid,
                    mode = $mode,
                    placement = $place,
                    eliminations = $elims,
                    assists = $assists,
                    deaths = $deaths,
                    damage_dealt = $dmgD,
                    damage_taken = $dmgT,
                    duration_seconds = $dur,
                    drop_spot = $drop,
                    tags = $tags,
                    notes = $notes
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", m.Id);
            cmd.Parameters.AddWithValue("$label", m.Label);
            cmd.Parameters.AddWithValue("$tid", (object?)m.TournamentId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mode", m.Mode ?? string.Empty);
            cmd.Parameters.AddWithValue("$place", (object?)m.Placement ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$elims", (object?)m.Eliminations ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$assists", (object?)m.Assists ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$deaths", (object?)m.Deaths ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dmgD", (object?)m.DamageDealt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dmgT", (object?)m.DamageTaken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dur", (object?)m.DurationSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$drop", m.DropSpot ?? string.Empty);
            cmd.Parameters.AddWithValue("$tags", m.Tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", m.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public string? DeleteMatch(string id)
    {
        lock (_lock)
        {
            var m = GetMatchById(id);
            if (m == null) return null;
            var linkedTracked = GetTrackedMatchByExternalId(m.FileHash);
            var payload = JsonSerializer.Serialize(new MatchUndoPayload
            {
                Match = m,
                TrackedMatch = linkedTracked,
                Clips = ReadClipLinksForMatch(m.Id)
            }, JsonOpts);
            var undoId = InsertDeletedRow("match", m.Label, payload);
            using var conn = OpenConnection();
            if (linkedTracked != null)
            {
                using var delTracked = conn.CreateCommand();
                delTracked.CommandText = "DELETE FROM tracked_matches WHERE id = $id";
                delTracked.Parameters.AddWithValue("$id", linkedTracked.Id);
                delTracked.ExecuteNonQuery();
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM matches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            return undoId;
        }
    }

    private TrackedMatch? GetTrackedMatchByExternalId(string externalId)
    {
        if (string.IsNullOrWhiteSpace(externalId)) return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
                   placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json
            FROM tracked_matches WHERE external_id = $ext LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$ext", externalId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var m = new TrackedMatch
        {
            Id = r.GetString(0),
            Game = r.GetString(1),
            ExternalId = r.GetString(2),
            SessionId = r.IsDBNull(3) ? null : r.GetString(3),
            Mode = r.GetString(4),
            Map = r.GetString(5),
            Agent = r.GetString(6),
            Kills = r.IsDBNull(7) ? null : r.GetInt32(7),
            Deaths = r.IsDBNull(8) ? null : r.GetInt32(8),
            Assists = r.IsDBNull(9) ? null : r.GetInt32(9),
            Damage = r.IsDBNull(10) ? null : r.GetInt32(10),
            Placement = r.IsDBNull(11) ? null : r.GetInt32(11),
            Score = r.IsDBNull(12) ? null : r.GetInt32(12),
            Win = r.IsDBNull(13) ? null : r.GetInt32(13) != 0,
            DurationSeconds = r.IsDBNull(14) ? null : r.GetInt32(14),
            StartedAtUtc = r.GetString(15),
            EndedAtUtc = r.IsDBNull(16) ? null : r.GetString(16),
            Source = r.GetString(17),
            Label = r.GetString(18),
            Notes = r.GetString(19),
            Corrected = r.GetInt32(20) != 0,
            CreatedAtUtc = r.GetString(21),
            Extra = ParseExtraJson(r.IsDBNull(22) ? null : r.GetString(22))
        };
        return m;
    }

    // ---------- Undo delete, tracked-match delete ----------

    private sealed class ClipLinkUndo
    {
        public string Id { get; set; } = string.Empty;
        public string? MatchId { get; set; }
        public string? SessionId { get; set; }
        public string? TrackedMatchId { get; set; }
    }

    private sealed class SessionUndoPayload
    {
        public SessionRecord? Session { get; set; }
        public List<string> MatchIds { get; set; } = new();
        public List<MatchRecord> Matches { get; set; } = new();
        public List<TrackedMatch> TrackedMatches { get; set; } = new();
        public List<ClipLinkUndo> Clips { get; set; } = new();
    }

    private sealed class MatchUndoPayload
    {
        public MatchRecord? Match { get; set; }
        public TrackedMatch? TrackedMatch { get; set; }
        public List<ClipLinkUndo> Clips { get; set; } = new();
    }

    private sealed class TrackedUndoPayload
    {
        public TrackedMatch? TrackedMatch { get; set; }
        public MatchRecord? Match { get; set; }
        public List<ClipLinkUndo> Clips { get; set; } = new();
    }

    private sealed class TournamentUndoPayload
    {
        public TournamentRecord? Tournament { get; set; }
        public List<string> MatchIds { get; set; } = new();
        public List<string> SessionIds { get; set; } = new();
    }

    private const int DeletedItemsKeep = 100;

    private List<ClipLinkUndo> ReadClipLinksForSession(string sessionId)
    {
        return ReadClipLinks(
            "session_id = $id OR match_id IN (SELECT id FROM matches WHERE session_id = $id) OR tracked_match_id IN (SELECT id FROM tracked_matches WHERE session_id = $id)",
            ("$id", sessionId));
    }

    private List<ClipLinkUndo> ReadClipLinksForMatch(string matchId)
        => ReadClipLinks("match_id = $id", ("$id", matchId));

    private List<ClipLinkUndo> ReadClipLinksForTracked(string trackedId, string? matchId)
        => ReadClipLinks("tracked_match_id = $id OR ($mid IS NOT NULL AND match_id = $mid)", ("$id", trackedId), ("$mid", matchId));

    private List<ClipLinkUndo> ReadClipLinks(string whereSql, params (string Name, object? Value)[] args)
    {
        var list = new List<ClipLinkUndo>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT id, match_id, session_id, tracked_match_id FROM clips WHERE {whereSql}";
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ClipLinkUndo
            {
                Id = r.GetString(0),
                MatchId = r.IsDBNull(1) ? null : r.GetString(1),
                SessionId = r.IsDBNull(2) ? null : r.GetString(2),
                TrackedMatchId = r.IsDBNull(3) ? null : r.GetString(3)
            });
        }
        return list;
    }

    private void RestoreClipLinks(List<ClipLinkUndo>? links)
    {
        if (links == null || links.Count == 0) return;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (var link in links)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE clips SET
                        match_id = CASE WHEN $mid IS NOT NULL AND EXISTS (SELECT 1 FROM matches WHERE id = $mid) THEN $mid ELSE NULL END,
                        session_id = $sid,
                        tracked_match_id = $tid
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$id", link.Id);
                cmd.Parameters.AddWithValue("$mid", (object?)link.MatchId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$sid", (object?)link.SessionId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$tid", (object?)link.TrackedMatchId ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private string InsertDeletedRow(string kind, string label, string payloadJson)
    {
        var id = Guid.NewGuid().ToString("N");
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO deleted_items (id, kind, label, payload_json, deleted_at_utc)
            VALUES ($id, $kind, $label, $payload, $at)
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$label", label ?? string.Empty);
        cmd.Parameters.AddWithValue("$payload", payloadJson);
        cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
        using var prune = conn.CreateCommand();
        prune.CommandText = $"DELETE FROM deleted_items WHERE id NOT IN (SELECT id FROM deleted_items ORDER BY deleted_at_utc DESC LIMIT {DeletedItemsKeep})";
        prune.ExecuteNonQuery();
        return id;
    }

    public List<DeletedItemRecord> ListDeleted(int limit = 50)
    {
        lock (_lock)
        {
            var list = new List<DeletedItemRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, kind, label, deleted_at_utc FROM deleted_items ORDER BY deleted_at_utc DESC LIMIT $lim";
            cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, DeletedItemsKeep));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new DeletedItemRecord
                {
                    Id = r.GetString(0),
                    Kind = r.GetString(1),
                    Label = r.GetString(2),
                    DeletedAtUtc = r.GetString(3)
                });
            }
            return list;
        }
    }

    /// <summary>Deletes one tracked match and returns an undo id (null when it does not exist).</summary>
    public string? DeleteTrackedMatchWithUndo(string id)
    {
        lock (_lock)
        {
            TrackedMatch? m = null;
            using (var conn = OpenConnection())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
                           placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json
                    FROM tracked_matches WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    m = new TrackedMatch
                    {
                        Id = r.GetString(0),
                        Game = r.GetString(1),
                        ExternalId = r.GetString(2),
                        SessionId = r.IsDBNull(3) ? null : r.GetString(3),
                        Mode = r.GetString(4),
                        Map = r.GetString(5),
                        Agent = r.GetString(6),
                        Kills = r.IsDBNull(7) ? null : r.GetInt32(7),
                        Deaths = r.IsDBNull(8) ? null : r.GetInt32(8),
                        Assists = r.IsDBNull(9) ? null : r.GetInt32(9),
                        Damage = r.IsDBNull(10) ? null : r.GetInt32(10),
                        Placement = r.IsDBNull(11) ? null : r.GetInt32(11),
                        Score = r.IsDBNull(12) ? null : r.GetInt32(12),
                        Win = r.IsDBNull(13) ? null : r.GetInt32(13) != 0,
                        DurationSeconds = r.IsDBNull(14) ? null : r.GetInt32(14),
                        StartedAtUtc = r.GetString(15),
                        EndedAtUtc = r.IsDBNull(16) ? null : r.GetString(16),
                        Source = r.GetString(17),
                        Label = r.GetString(18),
                        Notes = r.GetString(19),
                        Corrected = r.GetInt32(20) != 0,
                        CreatedAtUtc = r.GetString(21),
                        Extra = ParseExtraJson(r.IsDBNull(22) ? null : r.GetString(22))
                    };
                }
            }
            if (m == null) return null;
            var label = $"{m.Game} match · {m.StartedAtUtc}";
            var linkedMatch = GetMatchByFileHash(m.ExternalId);
            var payload = JsonSerializer.Serialize(new TrackedUndoPayload
            {
                TrackedMatch = m,
                Match = linkedMatch,
                Clips = ReadClipLinksForTracked(m.Id, linkedMatch?.Id)
            }, JsonOpts);
            var undoId = InsertDeletedRow("tracked_match", label, payload);
            using (var conn = OpenConnection())
            {
                if (linkedMatch != null)
                {
                    using var delMatch = conn.CreateCommand();
                    delMatch.CommandText = "DELETE FROM matches WHERE id = $id";
                    delMatch.Parameters.AddWithValue("$id", linkedMatch.Id);
                    delMatch.ExecuteNonQuery();
                }
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM tracked_matches WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            return undoId;
        }
    }

    private MatchRecord? GetMatchByFileHash(string fileHash)
    {
        if (string.IsNullOrWhiteSpace(fileHash)) return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM matches WHERE file_hash = $h LIMIT 1";
        cmd.Parameters.AddWithValue("$h", fileHash);
        var id = cmd.ExecuteScalar() as string;
        return id != null ? GetMatchById(id) : null;
    }

    private void InsertTrackedMatchRow(TrackedMatch m)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO tracked_matches
                (id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage, placement, score, win,
                 duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json)
            VALUES ($id, $game, $ext, $sid, $mode, $map, $agent, $k, $d, $a, $dmg, $pl, $score, $win,
                    $dur, $start, $end, $src, $label, $notes, $corr, $created, $extra)
            """;
        cmd.Parameters.AddWithValue("$id", m.Id);
        cmd.Parameters.AddWithValue("$game", m.Game);
        cmd.Parameters.AddWithValue("$ext", m.ExternalId);
        cmd.Parameters.AddWithValue("$sid", (object?)m.SessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$mode", m.Mode ?? string.Empty);
        cmd.Parameters.AddWithValue("$map", m.Map ?? string.Empty);
        cmd.Parameters.AddWithValue("$agent", m.Agent ?? string.Empty);
        cmd.Parameters.AddWithValue("$k", (object?)m.Kills ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$d", (object?)m.Deaths ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$a", (object?)m.Assists ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dmg", (object?)m.Damage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pl", (object?)m.Placement ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$score", (object?)m.Score ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$win", m.Win.HasValue ? (m.Win.Value ? 1 : 0) : DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", (object?)m.DurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$start", m.StartedAtUtc);
        cmd.Parameters.AddWithValue("$end", (object?)m.EndedAtUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$src", string.IsNullOrWhiteSpace(m.Source) ? "auto" : m.Source);
        cmd.Parameters.AddWithValue("$label", m.Label ?? string.Empty);
        cmd.Parameters.AddWithValue("$notes", m.Notes ?? string.Empty);
        cmd.Parameters.AddWithValue("$corr", m.Corrected ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", string.IsNullOrWhiteSpace(m.CreatedAtUtc) ? DateTime.UtcNow.ToString("O") : m.CreatedAtUtc);
        cmd.Parameters.AddWithValue("$extra", JsonSerializer.Serialize(m.Extra ?? new Dictionary<string, double>(), JsonOpts));
        cmd.ExecuteNonQuery();
    }

    internal static Dictionary<string, double> ParseExtraJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, double>();
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
            return parsed ?? new Dictionary<string, double>();
        }
        catch
        {
            return new Dictionary<string, double>();
        }
    }

    /// <summary>Restores a deleted session, match, tournament or tracked match from the undo list.</summary>
    public DeletedRestoreResult RestoreDeleted(string undoId)
    {
        string kind, label, payload;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT kind, label, payload_json FROM deleted_items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", undoId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return new DeletedRestoreResult { Ok = false, Message = "That deleted item is no longer available." };
            kind = r.GetString(0);
            label = r.GetString(1);
            payload = r.GetString(2);
        }

        string message;
        try
        {
            switch (kind)
            {
                case "session":
                {
                    var p = JsonSerializer.Deserialize<SessionUndoPayload>(payload, JsonOpts);
                    var s = p?.Session ?? throw new InvalidOperationException("Invalid undo data.");
                    if (GetSessionById(s.Id) == null) InsertSession(s); else UpdateSession(s);
                    int reattached = 0;
                    foreach (var match in p!.Matches)
                    {
                        if (GetMatchById(match.Id) == null)
                        {
                            match.SessionId = s.Id;
                            InsertMatch(match);
                            reattached++;
                        }
                    }
                    foreach (var tm in p.TrackedMatches)
                    {
                        tm.SessionId = s.Id;
                        InsertTrackedMatchRow(tm);
                        reattached++;
                    }
                    using var conn = OpenConnection();
                    foreach (var mid in p.MatchIds)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "UPDATE matches SET session_id = $sid WHERE id = $mid AND session_id IS NULL";
                        cmd.Parameters.AddWithValue("$sid", s.Id);
                        cmd.Parameters.AddWithValue("$mid", mid);
                        reattached += cmd.ExecuteNonQuery();
                    }
                    RestoreClipLinks(p.Clips);
                    message = $"Session \"{s.Name}\" restored" + (reattached > 0 ? $" with {reattached} match(es)." : ".");
                    break;
                }
                case "tournament":
                {
                    var p = JsonSerializer.Deserialize<TournamentUndoPayload>(payload, JsonOpts);
                    var t = p?.Tournament ?? throw new InvalidOperationException("Invalid undo data.");
                    if (GetTournamentById(t.Id) == null) UpsertTournament(t);
                    else
                    {
                        t.CreatedAtUtc = GetTournamentById(t.Id)!.CreatedAtUtc;
                        UpsertTournament(t);
                    }
                    int reattached = 0;
                    using var conn = OpenConnection();
                    foreach (var mid in p!.MatchIds)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "UPDATE matches SET tournament_id = $tid WHERE id = $mid AND tournament_id IS NULL";
                        cmd.Parameters.AddWithValue("$tid", t.Id);
                        cmd.Parameters.AddWithValue("$mid", mid);
                        reattached += cmd.ExecuteNonQuery();
                    }
                    foreach (var sid in p.SessionIds)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "UPDATE sessions SET tournament_id = $tid WHERE id = $sid AND tournament_id IS NULL";
                        cmd.Parameters.AddWithValue("$tid", t.Id);
                        cmd.Parameters.AddWithValue("$sid", sid);
                        reattached += cmd.ExecuteNonQuery();
                    }
                    message = $"Tournament \"{t.Name}\" restored" + (reattached > 0 ? $" with {reattached} linked item(s)." : ".");
                    break;
                }
                case "match":
                {
                    var p = JsonSerializer.Deserialize<MatchUndoPayload>(payload, JsonOpts);
                    var m = p?.Match;
                    if (m == null)
                    {
                        var legacy = JsonSerializer.Deserialize<MatchRecord>(payload, JsonOpts);
                        if (legacy != null) p = new MatchUndoPayload { Match = legacy };
                        m = p?.Match;
                    }
                    if (m == null) throw new InvalidOperationException("Invalid undo data.");
                    if (GetMatchById(m.Id) == null) InsertMatch(m); else UpdateMatchStats(m);
                    if (p!.TrackedMatch != null)
                    {
                        lock (_lock) InsertTrackedMatchRow(p.TrackedMatch);
                        message = $"Match \"{m.Label}\" restored with its tracked match.";
                    }
                    else message = $"Match \"{m.Label}\" restored.";
                    RestoreClipLinks(p.Clips);
                    break;
                }
                case "tracked_match":
                {
                    var p = JsonSerializer.Deserialize<TrackedUndoPayload>(payload, JsonOpts);
                    var m = p?.TrackedMatch;
                    if (m == null)
                    {
                        var legacy = JsonSerializer.Deserialize<TrackedMatch>(payload, JsonOpts);
                        if (legacy != null) p = new TrackedUndoPayload { TrackedMatch = legacy };
                        m = p?.TrackedMatch;
                    }
                    if (m == null) throw new InvalidOperationException("Invalid undo data.");
                    lock (_lock) InsertTrackedMatchRow(m);
                    if (p!.Match != null)
                    {
                        if (GetMatchById(p.Match.Id) == null) InsertMatch(p.Match); else UpdateMatchStats(p.Match);
                        message = "Tracked match restored with its archived replay.";
                    }
                    else message = "Tracked match restored.";
                    RestoreClipLinks(p.Clips);
                    break;
                }
                default:
                    throw new InvalidOperationException("Unknown deleted item type.");
            }
        }
        catch (Exception ex)
        {
            return new DeletedRestoreResult { Ok = false, Kind = kind, Label = label, Message = "Could not restore item: " + ex.Message };
        }

        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM deleted_items WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", undoId);
            cmd.ExecuteNonQuery();
        }
        return new DeletedRestoreResult { Ok = true, Kind = kind, Label = label, Message = message };
    }

    // ---------- Diagnostics & repair ----------

    private static (bool ok, string text) CheckIntegrity(SqliteConnection conn)
    {
        var lines = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        using var r = cmd.ExecuteReader();
        while (r.Read()) lines.Add(r.GetString(0));
        var text = lines.Count == 0 ? "no result" : string.Join("; ", lines.Take(12));
        return (lines.Count == 1 && string.Equals(lines[0], "ok", StringComparison.OrdinalIgnoreCase), text);
    }

    private static long ScalarLong(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v == null || v == DBNull.Value ? 0 : Convert.ToInt64(v);
    }

    public DatabaseDiagnostics GetDiagnostics()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            var integrity = CheckIntegrity(conn);
            int fkIssues = 0;
            try
            {
                using var fk = conn.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check";
                using var r = fk.ExecuteReader();
                while (r.Read()) fkIssues++;
            }
            catch { }
            long dbBytes = 0, walBytes = 0;
            try { if (File.Exists(_dbPath)) dbBytes = new FileInfo(_dbPath).Length; } catch { }
            try { if (File.Exists(_dbPath + "-wal")) walBytes = new FileInfo(_dbPath + "-wal").Length; } catch { }
            return new DatabaseDiagnostics
            {
                IntegrityOk = integrity.ok,
                IntegrityText = integrity.text,
                ForeignKeyIssues = fkIssues,
                Sessions = (int)ScalarLong(conn, "SELECT COUNT(*) FROM sessions"),
                Matches = (int)ScalarLong(conn, "SELECT COUNT(*) FROM matches"),
                TrackedMatches = (int)ScalarLong(conn, "SELECT COUNT(*) FROM tracked_matches"),
                Tournaments = (int)ScalarLong(conn, "SELECT COUNT(*) FROM tournaments"),
                Clips = (int)ScalarLong(conn, "SELECT COUNT(*) FROM clips"),
                DeletedItems = (int)ScalarLong(conn, "SELECT COUNT(*) FROM deleted_items"),
                DatabaseBytes = dbBytes,
                WalBytes = walBytes
            };
        }
    }

    /// <summary>Repairs broken links, rebuilds indexes and compacts the database.</summary>
    public DatabaseRepairResult Repair()
    {
        lock (_lock)
        {
            var actions = new List<string>();
            try
            {
                InitializeSchema();
                using var conn = OpenConnection();

                var integrityBefore = CheckIntegrity(conn);
                if (!integrityBefore.ok)
                {
                    return new DatabaseRepairResult
                    {
                        Ok = false,
                        Summary = "The database file is damaged. Restore a backup below to recover your data.",
                        IntegrityOkAfter = false,
                        IntegrityTextAfter = integrityBefore.text
                    };
                }

                void Run(string sql, string description, bool reportAlways = false)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = sql;
                    var n = cmd.ExecuteNonQuery();
                    if (reportAlways || n > 0) actions.Add(n > 0 ? $"{description} ({n})" : description);
                }

                Run("UPDATE matches SET session_id = NULL WHERE session_id IS NOT NULL AND session_id NOT IN (SELECT id FROM sessions)", "Detached matches from missing sessions");
                Run("UPDATE matches SET tournament_id = NULL WHERE tournament_id IS NOT NULL AND tournament_id NOT IN (SELECT id FROM tournaments)", "Detached matches from missing tournaments");
                Run("UPDATE sessions SET tournament_id = NULL WHERE tournament_id IS NOT NULL AND tournament_id NOT IN (SELECT id FROM tournaments)", "Detached sessions from missing tournaments");
                Run("UPDATE clips SET match_id = NULL WHERE match_id IS NOT NULL AND match_id NOT IN (SELECT id FROM matches)", "Detached clips from missing matches");
                Run("UPDATE clips SET session_id = NULL WHERE session_id IS NOT NULL AND session_id NOT IN (SELECT id FROM sessions)", "Detached clips from missing sessions");
                Run("UPDATE clips SET tracked_match_id = NULL WHERE tracked_match_id IS NOT NULL AND tracked_match_id NOT IN (SELECT id FROM tracked_matches)", "Detached clips from missing tracked matches");
                Run("UPDATE tracked_matches SET session_id = NULL WHERE session_id IS NOT NULL AND session_id NOT IN (SELECT id FROM sessions)", "Detached tracked matches from missing sessions");
                Run("DELETE FROM tracked_pending WHERE game = '' OR external_id = ''", "Removed invalid pending tracker rows");

                using (var reindex = conn.CreateCommand()) { reindex.CommandText = "REINDEX"; reindex.ExecuteNonQuery(); actions.Add("Rebuilt database indexes"); }
                using (var vac = conn.CreateCommand()) { vac.CommandText = "VACUUM"; vac.ExecuteNonQuery(); actions.Add("Compacted database (VACUUM)"); }
                try { using var ck = conn.CreateCommand(); ck.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; ck.ExecuteNonQuery(); } catch { }

                var integrityAfter = CheckIntegrity(conn);
                return new DatabaseRepairResult
                {
                    Ok = integrityAfter.ok,
                    Summary = integrityAfter.ok ? "Database repaired successfully." : "Repair finished, but the integrity check reported problems. Restore a backup.",
                    Actions = actions,
                    IntegrityOkAfter = integrityAfter.ok,
                    IntegrityTextAfter = integrityAfter.text
                };
            }
            catch (Exception ex)
            {
                return new DatabaseRepairResult
                {
                    Ok = false,
                    Summary = "Repair failed: " + ex.Message,
                    Actions = actions
                };
            }
        }
    }

    public HashSet<string> GetAllMatchHashes()
    {
        lock (_lock)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_hash FROM matches";
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
            return set;
        }
    }

    // ---------- Clips ----------

    /// <summary>Removes one clip from the index only. The file on disk is never touched; the path is excluded from future scans.</summary>
    public void RemoveClipFromIndex(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            string? filePath = null;
            string fileName = string.Empty;
            string folderGroup = string.Empty;
            using (var select = conn.CreateCommand())
            {
                select.Transaction = tx;
                select.CommandText = "SELECT file_path, file_name, folder_group FROM clips WHERE id = $id LIMIT 1";
                select.Parameters.AddWithValue("$id", id);
                using var r = select.ExecuteReader();
                if (r.Read())
                {
                    filePath = r.GetString(0);
                    fileName = r.GetString(1);
                    folderGroup = r.GetString(2);
                }
            }
            if (string.IsNullOrWhiteSpace(filePath)) return;

            using (var exclude = conn.CreateCommand())
            {
                exclude.Transaction = tx;
                exclude.CommandText = """
                    INSERT INTO clip_index_exclusions (file_path, file_name, folder_group, excluded_at_utc)
                    VALUES ($path, $name, $folder, $at)
                    ON CONFLICT(file_path) DO UPDATE SET
                        file_name = excluded.file_name,
                        folder_group = excluded.folder_group,
                        excluded_at_utc = excluded.excluded_at_utc
                    """;
                exclude.Parameters.AddWithValue("$path", filePath);
                exclude.Parameters.AddWithValue("$name", fileName);
                exclude.Parameters.AddWithValue("$folder", folderGroup);
                exclude.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
                exclude.ExecuteNonQuery();
            }
            using (var delete = conn.CreateCommand())
            {
                delete.Transaction = tx;
                delete.CommandText = "DELETE FROM clips WHERE id = $id; DELETE FROM clip_local_analysis WHERE clip_id = $id; DELETE FROM clip_text_index WHERE clip_id = $id;";
                delete.Parameters.AddWithValue("$id", id);
                delete.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public List<string> GetClipExclusions()
    {
        lock (_lock)
        {
            var list = new List<string>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_path FROM clip_index_exclusions ORDER BY excluded_at_utc DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        }
    }

    public List<ClipRecord> GetClipExclusionRecords()
    {
        lock (_lock)
        {
            var list = new List<ClipRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_path, file_name, folder_group, excluded_at_utc FROM clip_index_exclusions ORDER BY excluded_at_utc DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var path = r.GetString(0);
                var at = r.IsDBNull(3) ? string.Empty : r.GetString(3);
                list.Add(new ClipRecord
                {
                    Id = path,
                    FilePath = path,
                    FileName = r.IsDBNull(1) || string.IsNullOrWhiteSpace(r.GetString(1)) ? Path.GetFileName(path) : r.GetString(1),
                    FolderGroup = r.IsDBNull(2) ? string.Empty : r.GetString(2),
                    CreatedAtUtc = at,
                    ModifiedAtUtc = at
                });
            }
            return list;
        }
    }

    public void RemoveClipExclusion(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clip_index_exclusions WHERE file_path = $path COLLATE NOCASE";
            cmd.Parameters.AddWithValue("$path", filePath);
            cmd.ExecuteNonQuery();
        }
    }

    public int ClearClipExclusions()
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clip_index_exclusions";
            return cmd.ExecuteNonQuery();
        }
    }

    public List<ClipRecord> GetClips()
    {
        lock (_lock)
        {
            var list = new List<ClipRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT c.id, c.file_name, c.file_path, c.folder_group, c.source_root,
                       c.file_size_bytes, c.created_at_utc, c.modified_at_utc,
                       c.match_id,
                       COALESCE(m.label, CASE WHEN tm.id IS NULL THEN NULL ELSE COALESCE(NULLIF(tm.label, ''), NULLIF(tm.map, ''), NULLIF(tm.mode, ''), 'Match') END) AS match_label,
                       c.is_favorite, c.tags, c.notes,
                       COALESCE(m.session_id, tm.session_id, c.session_id) AS linked_session_id,
                       COALESCE(ms.name, ts.name, s.name) AS linked_session_name,
                       c.tracked_match_id,
                       CASE WHEN tm.id IS NULL THEN NULL ELSE COALESCE(NULLIF(tm.label, ''), NULLIF(tm.map, ''), NULLIF(tm.mode, ''), 'Match') END AS tracked_label,
                       c.link_excluded,
                       c.recorded_at_utc, c.duration_seconds,
                       c.recorded_time_source, c.content_hash, c.inspected_utc, c.link_source, c.needs_review, c.review_reason,
                       COALESCE(c.title, ''), COALESCE(a.highlight_score, 0), a.peak_seconds, COALESCE(a.reasons_json, '[]'),
                       COALESCE(a.motion_score, 0), COALESCE(a.loudness_score, 0),
                       CASE WHEN EXISTS (SELECT 1 FROM clip_text_index t WHERE t.clip_id = c.id AND trim(t.text) <> '') THEN 1 ELSE 0 END
                FROM clips c
                LEFT JOIN matches m ON m.id = c.match_id
                LEFT JOIN sessions s ON s.id = c.session_id
                LEFT JOIN sessions ms ON ms.id = m.session_id
                LEFT JOIN tracked_matches tm ON tm.id = c.tracked_match_id
                LEFT JOIN sessions ts ON ts.id = tm.session_id
                LEFT JOIN clip_local_analysis a ON a.clip_id = c.id
                ORDER BY c.modified_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ClipRecord
                {
                    Id = r.GetString(0),
                    FileName = r.GetString(1),
                    FilePath = r.GetString(2),
                    FolderGroup = r.GetString(3),
                    SourceRoot = r.GetString(4),
                    FileSizeBytes = r.GetInt64(5),
                    CreatedAtUtc = r.GetString(6),
                    ModifiedAtUtc = r.GetString(7),
                    MatchId = r.IsDBNull(8) ? null : r.GetString(8),
                    MatchLabel = r.IsDBNull(9) ? null : r.GetString(9),
                    IsFavorite = r.GetInt32(10) != 0,
                    Tags = r.GetString(11),
                    Notes = r.GetString(12),
                    SessionId = r.IsDBNull(13) ? null : r.GetString(13),
                    SessionName = r.IsDBNull(14) ? null : r.GetString(14),
                    TrackedMatchId = r.IsDBNull(15) ? null : r.GetString(15),
                    TrackedMatchLabel = r.IsDBNull(16) ? null : r.GetString(16),
                    LinkExcluded = !r.IsDBNull(17) && r.GetInt32(17) != 0,
                    RecordedAtUtc = r.IsDBNull(18) ? null : r.GetString(18),
                    DurationSeconds = r.IsDBNull(19) ? null : r.GetInt32(19),
                    RecordedTimeSource = r.IsDBNull(20) ? null : r.GetString(20),
                    ContentHash = r.IsDBNull(21) ? null : r.GetString(21),
                    InspectedUtc = r.IsDBNull(22) ? null : r.GetString(22),
                    LinkSource = r.IsDBNull(23) ? null : r.GetString(23),
                    NeedsReview = !r.IsDBNull(24) && r.GetInt32(24) != 0,
                    ReviewReason = r.IsDBNull(25) ? null : r.GetString(25),
                    Title = r.IsDBNull(26) ? string.Empty : r.GetString(26),
                    HighlightScore = r.IsDBNull(27) ? 0 : r.GetDouble(27),
                    HighlightPeakSeconds = r.IsDBNull(28) ? null : r.GetDouble(28),
                    HighlightReasons = ParseReasonsJson(r.IsDBNull(29) ? null : r.GetString(29)),
                    HasTranscript = !r.IsDBNull(32) && r.GetInt32(32) != 0,
                    TimeSource = r.IsDBNull(18) || string.IsNullOrWhiteSpace(r.GetString(18)) ? "file"
                        : r.IsDBNull(20) || string.IsNullOrWhiteSpace(r.GetString(20)) || r.GetString(20) == "video" ? "video"
                        : r.GetString(20)
                });
            }
            return list;
        }
    }

    private static bool IsDBNull(SqliteDataReader r, int index) => r.IsDBNull(index);

    public void UpsertClip(ClipRecord c)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO clips (id, file_name, file_path, folder_group, source_root, file_size_bytes, created_at_utc, modified_at_utc, recorded_at_utc, duration_seconds, recorded_time_source, content_hash, inspected_utc, match_id, session_id, tracked_match_id, link_excluded, is_favorite, tags, notes, title)
                VALUES ($id, $name, $path, $group, $root, $size, $created, $mod, $rec, $dur, $tsrc, $hash, $insp, $mid, $sid, $tid, $excluded, $fav, $tags, $notes, $title)
                ON CONFLICT(file_path) DO UPDATE SET
                    file_name = excluded.file_name,
                    folder_group = excluded.folder_group,
                    source_root = excluded.source_root,
                    file_size_bytes = excluded.file_size_bytes,
                    modified_at_utc = excluded.modified_at_utc,
                    recorded_at_utc = CASE WHEN clips.recorded_time_source = 'manual' THEN clips.recorded_at_utc ELSE excluded.recorded_at_utc END,
                    recorded_time_source = CASE WHEN clips.recorded_time_source = 'manual' THEN 'manual' ELSE excluded.recorded_time_source END,
                    duration_seconds = excluded.duration_seconds,
                    content_hash = excluded.content_hash,
                    inspected_utc = excluded.inspected_utc
                """;
            cmd.Parameters.AddWithValue("$id", c.Id);
            cmd.Parameters.AddWithValue("$name", c.FileName);
            cmd.Parameters.AddWithValue("$path", c.FilePath);
            cmd.Parameters.AddWithValue("$group", c.FolderGroup);
            cmd.Parameters.AddWithValue("$root", c.SourceRoot);
            cmd.Parameters.AddWithValue("$size", c.FileSizeBytes);
            cmd.Parameters.AddWithValue("$created", c.CreatedAtUtc);
            cmd.Parameters.AddWithValue("$mod", c.ModifiedAtUtc);
            cmd.Parameters.AddWithValue("$rec", (object?)c.RecordedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dur", (object?)c.DurationSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tsrc", (object?)c.RecordedTimeSource ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hash", (object?)c.ContentHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$insp", (object?)c.InspectedUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mid", (object?)c.MatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sid", (object?)c.SessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tid", (object?)c.TrackedMatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$excluded", c.LinkExcluded ? 1 : 0);
            cmd.Parameters.AddWithValue("$fav", c.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$tags", c.Tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", c.Notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$title", c.Title ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateClipMetadata(string id, string? matchId, bool isFavorite, string tags, string notes, string? title = null)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE clips SET
                    match_id = $mid,
                    is_favorite = $fav,
                    tags = $tags,
                    notes = $notes,
                    title = COALESCE($title, title)
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$mid", (object?)matchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$tags", tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$title", (object?)title ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Updates only the link columns of a clip (archived match, session and/or tracked match).</summary>
    public void UpdateClipLink(string id, string? matchId, string? sessionId, string? trackedMatchId, bool excluded, string? linkSource = "auto")
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE clips SET
                    match_id = $mid,
                    session_id = $sid,
                    tracked_match_id = $tid,
                    link_excluded = $ex,
                    link_source = $src,
                    needs_review = 0,
                    review_reason = ''
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$mid", (object?)matchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sid", (object?)sessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tid", (object?)trackedMatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ex", excluded ? 1 : 0);
            cmd.Parameters.AddWithValue("$src", string.IsNullOrWhiteSpace(linkSource) ? DBNull.Value : linkSource);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetClipReview(string id, bool needsReview, string? reviewReason)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET needs_review = $nr, review_reason = $rr WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$nr", needsReview ? 1 : 0);
            cmd.Parameters.AddWithValue("$rr", reviewReason ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateClipTime(string id, string? recordedAtUtc, string? timeSource, int? durationSeconds = null)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE clips SET
                    recorded_at_utc = $rec,
                    recorded_time_source = $src,
                    duration_seconds = COALESCE($dur, duration_seconds),
                    needs_review = 0,
                    review_reason = ''
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$rec", (object?)recordedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$src", (object?)timeSource ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dur", (object?)durationSeconds ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Returns the session id of a tracked match, or null when the id is not a tracked match.</summary>
    public string? GetTrackedMatchSessionId(string trackedMatchId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT session_id FROM tracked_matches WHERE id = $id LIMIT 1";
            cmd.Parameters.AddWithValue("$id", trackedMatchId);
            var value = cmd.ExecuteScalar();
            return value == null || value == DBNull.Value ? null : Convert.ToString(value);
        }
    }

    /// <summary>True when a tracked match exists with this id.</summary>
    public bool TrackedMatchExists(string trackedMatchId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tracked_matches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", trackedMatchId);
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }
    }

    /// <summary>All tracked matches with their session and time info, used for clip auto-linking.</summary>
    public List<TrackedMatch> GetAllTrackedMatchesForClips()
    {
        lock (_lock)
        {
            var list = new List<TrackedMatch>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
                       placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json
                FROM tracked_matches
                WHERE session_id IS NOT NULL AND session_id <> ''
                ORDER BY started_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TrackedMatch
                {
                    Id = r.GetString(0),
                    Game = r.GetString(1),
                    ExternalId = r.GetString(2),
                    SessionId = r.IsDBNull(3) ? null : r.GetString(3),
                    Mode = r.GetString(4),
                    Map = r.GetString(5),
                    Agent = r.GetString(6),
                    Kills = r.IsDBNull(7) ? null : r.GetInt32(7),
                    Deaths = r.IsDBNull(8) ? null : r.GetInt32(8),
                    Assists = r.IsDBNull(9) ? null : r.GetInt32(9),
                    Damage = r.IsDBNull(10) ? null : r.GetInt32(10),
                    Placement = r.IsDBNull(11) ? null : r.GetInt32(11),
                    Score = r.IsDBNull(12) ? null : r.GetInt32(12),
                    Win = r.IsDBNull(13) ? null : r.GetInt32(13) != 0,
                    DurationSeconds = r.IsDBNull(14) ? null : r.GetInt32(14),
                    StartedAtUtc = r.GetString(15),
                    EndedAtUtc = r.IsDBNull(16) ? null : r.GetString(16),
                    Source = r.GetString(17),
                    Label = r.GetString(18),
                    Notes = r.GetString(19),
                    Corrected = r.GetInt32(20) != 0,
                    CreatedAtUtc = r.GetString(21),
                    Extra = ParseExtraJson(r.IsDBNull(22) ? null : r.GetString(22))
                });
            }
            return list;
        }
    }

    public void RemoveMissingClips(HashSet<string> configuredRoots, HashSet<string> scannedRoots, HashSet<string> existingPaths)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var select = conn.CreateCommand();
            select.CommandText = "SELECT id, file_path, source_root FROM clips";
            var toDelete = new List<string>();
            using (var r = select.ExecuteReader())
            {
                while (r.Read())
                {
                    var filePath = r.GetString(1);
                    if (existingPaths.Contains(filePath)) continue;
                    var root = r.IsDBNull(2) ? string.Empty : r.GetString(2);
                    // A configured folder that could not be scanned (offline drive, busy network share,
                    // missing folder) keeps its clip rows so favorites, tags, notes and links survive.
                    if (configuredRoots.Contains(root) && !scannedRoots.Contains(root)) continue;
                    toDelete.Add(r.GetString(0));
                }
            }
            foreach (var id in toDelete)
            {
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM clips WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
        }
    }

    private static TournamentScoringConfig DeserializeScoring(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TournamentScoringConfig>(json, JsonOpts) ?? new TournamentScoringConfig();
        }
        catch
        {
            return new TournamentScoringConfig();
        }
    }
}
