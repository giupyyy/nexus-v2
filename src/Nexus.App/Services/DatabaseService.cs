using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class DatabaseService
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

    public DatabaseService()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NEXUS");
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
                """;
            cmd.ExecuteNonQuery();

            // Non-destructive migration for databases created before auto tracking.
            EnsureColumn(conn, "sessions", "game", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(conn, "sessions", "source", "TEXT NOT NULL DEFAULT 'manual'");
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
            using var src = OpenConnection();
            using var dest = new SqliteConnection($"Data Source={destinationPath}");
            dest.Open();
            src.BackupDatabase(dest);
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

    public void DeleteTournament(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tournaments WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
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
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1) AS wins,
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
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1) AS wins,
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
                         + (SELECT COUNT(*) FROM tracked_matches tm WHERE tm.session_id = s.id) AS match_count,
                       (SELECT COALESCE(SUM(m.eliminations), 0) FROM matches m WHERE m.session_id = s.id) AS total_elims,
                       (SELECT COUNT(*) FROM matches m WHERE m.session_id = s.id AND m.placement = 1) AS wins,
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
            cmd.Parameters.AddWithValue("$notes", s.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteSession(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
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
                       m.is_encrypted, m.mode, m.placement, m.eliminations, m.assists,
                       m.damage_dealt, m.damage_taken, m.drop_spot, m.tags, m.notes, m.created_at_utc,
                       (SELECT COUNT(*) FROM clips c WHERE c.match_id = m.id) AS clip_count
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
                       m.is_encrypted, m.mode, m.placement, m.eliminations, m.assists,
                       m.damage_dealt, m.damage_taken, m.drop_spot, m.tags, m.notes, m.created_at_utc,
                       (SELECT COUNT(*) FROM clips c WHERE c.match_id = m.id) AS clip_count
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
            DamageDealt = r.IsDBNull(20) ? null : r.GetInt32(20),
            DamageTaken = r.IsDBNull(21) ? null : r.GetInt32(21),
            DropSpot = r.GetString(22),
            Tags = r.GetString(23),
            Notes = r.GetString(24),
            CreatedAtUtc = r.GetString(25),
            ClipCount = r.GetInt32(26),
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
                    mode, placement, eliminations, assists, damage_dealt, damage_taken,
                    drop_spot, tags, notes, created_at_utc
                ) VALUES (
                    $id, $sid, $tid, $gnum, $label,
                    $oname, $opath, $apath, $hash,
                    $size, $rec, $dur, $cl, $enc,
                    $mode, $place, $elims, $assists, $dmgD, $dmgT,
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
            cmd.Parameters.AddWithValue("$dmgD", (object?)m.DamageDealt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dmgT", (object?)m.DamageTaken ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dur", (object?)m.DurationSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$drop", m.DropSpot ?? string.Empty);
            cmd.Parameters.AddWithValue("$tags", m.Tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", m.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteMatch(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM matches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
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
                       c.match_id, m.label, c.is_favorite, c.tags, c.notes
                FROM clips c
                LEFT JOIN matches m ON m.id = c.match_id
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
                    Notes = r.GetString(12)
                });
            }
            return list;
        }
    }

    public void UpsertClip(ClipRecord c)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO clips (id, file_name, file_path, folder_group, source_root, file_size_bytes, created_at_utc, modified_at_utc, match_id, is_favorite, tags, notes)
                VALUES ($id, $name, $path, $group, $root, $size, $created, $mod, $mid, $fav, $tags, $notes)
                ON CONFLICT(file_path) DO UPDATE SET
                    file_name = excluded.file_name,
                    folder_group = excluded.folder_group,
                    source_root = excluded.source_root,
                    file_size_bytes = excluded.file_size_bytes,
                    modified_at_utc = excluded.modified_at_utc
                """;
            cmd.Parameters.AddWithValue("$id", c.Id);
            cmd.Parameters.AddWithValue("$name", c.FileName);
            cmd.Parameters.AddWithValue("$path", c.FilePath);
            cmd.Parameters.AddWithValue("$group", c.FolderGroup);
            cmd.Parameters.AddWithValue("$root", c.SourceRoot);
            cmd.Parameters.AddWithValue("$size", c.FileSizeBytes);
            cmd.Parameters.AddWithValue("$created", c.CreatedAtUtc);
            cmd.Parameters.AddWithValue("$mod", c.ModifiedAtUtc);
            cmd.Parameters.AddWithValue("$mid", (object?)c.MatchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fav", c.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$tags", c.Tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", c.Notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateClipMetadata(string id, string? matchId, bool isFavorite, string tags, string notes)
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
                    notes = $notes
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$mid", (object?)matchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$tags", tags ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", notes ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveMissingClips(HashSet<string> existingPaths)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var select = conn.CreateCommand();
            select.CommandText = "SELECT id, file_path FROM clips";
            var toDelete = new List<string>();
            using (var r = select.ExecuteReader())
            {
                while (r.Read())
                {
                    if (!existingPaths.Contains(r.GetString(1)))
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
