using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

/// <summary>Data access for the automatic tracking tables (shares nexus.db with the rest of NEXUS).</summary>
public sealed class TrackingRepository
{
    private readonly string _dbPath;
    private readonly object _lock = new();

    public TrackingRepository(DatabaseService db)
    {
        _dbPath = db.DatabasePath;
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath};Cache=Shared");
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    // ---------- Config ----------

    public TrackingConfigRecord GetConfig(string game)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT game, enabled, config_json, secret_dpapi, updated_at_utc FROM tracking_config WHERE game = $g";
            cmd.Parameters.AddWithValue("$g", game);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                return new TrackingConfigRecord
                {
                    Game = r.GetString(0),
                    Enabled = r.GetInt32(1) != 0,
                    ConfigJson = r.GetString(2),
                    SecretProtected = r.GetString(3),
                    UpdatedAtUtc = r.GetString(4)
                };
            }
            return new TrackingConfigRecord { Game = game };
        }
    }

    public List<TrackingConfigRecord> GetAllConfigs()
    {
        lock (_lock)
        {
            var list = new List<TrackingConfigRecord>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT game, enabled, config_json, secret_dpapi, updated_at_utc FROM tracking_config";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TrackingConfigRecord
                {
                    Game = r.GetString(0),
                    Enabled = r.GetInt32(1) != 0,
                    ConfigJson = r.GetString(2),
                    SecretProtected = r.GetString(3),
                    UpdatedAtUtc = r.GetString(4)
                });
            }
            return list;
        }
    }

    public void SaveConfig(TrackingConfigRecord rec)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tracking_config (game, enabled, config_json, secret_dpapi, updated_at_utc)
                VALUES ($g, $en, $cfg, $sec, $upd)
                ON CONFLICT(game) DO UPDATE SET
                    enabled = excluded.enabled,
                    config_json = excluded.config_json,
                    secret_dpapi = excluded.secret_dpapi,
                    updated_at_utc = excluded.updated_at_utc
                """;
            cmd.Parameters.AddWithValue("$g", rec.Game);
            cmd.Parameters.AddWithValue("$en", rec.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$cfg", string.IsNullOrWhiteSpace(rec.ConfigJson) ? "{}" : rec.ConfigJson);
            cmd.Parameters.AddWithValue("$sec", rec.SecretProtected ?? string.Empty);
            cmd.Parameters.AddWithValue("$upd", string.IsNullOrWhiteSpace(rec.UpdatedAtUtc) ? DateTime.UtcNow.ToString("O") : rec.UpdatedAtUtc);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- Tracked matches ----------

    private const string MatchColumns =
        "id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage, placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json, is_favorite";

    private static TrackedMatch ReadMatch(SqliteDataReader r) => new()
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
        Extra = ParseExtra(r.IsDBNull(22) ? null : r.GetString(22)),
        IsFavorite = r.GetInt32(23) != 0
    };

    private static Dictionary<string, double> ParseExtra(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
            return parsed != null ? new Dictionary<string, double>(parsed) : new();
        }
        catch
        {
            return new();
        }
    }

    /// <summary>Inserts a match. Returns false when (game, external_id) already exists (no duplicates).</summary>
    public bool InsertTrackedMatch(TrackedMatch m)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO tracked_matches ({MatchColumns})
                VALUES ($id, $game, $ext, $sid, $mode, $map, $agent, $k, $d, $a, $dmg, $pl, $score, $win, $dur, $start, $end, $src, $label, $notes, $corr, $created, $extra, $fav)
                ON CONFLICT(game, external_id) DO NOTHING
                """;
            cmd.Parameters.AddWithValue("$id", string.IsNullOrWhiteSpace(m.Id) ? Guid.NewGuid().ToString("N") : m.Id);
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
            cmd.Parameters.AddWithValue("$extra", JsonSerializer.Serialize(m.Extra ?? new Dictionary<string, double>()));
            cmd.Parameters.AddWithValue("$fav", m.IsFavorite ? 1 : 0);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool TrackedMatchExists(string game, string externalId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM tracked_matches WHERE game = $g AND external_id = $e LIMIT 1";
            cmd.Parameters.AddWithValue("$g", game);
            cmd.Parameters.AddWithValue("$e", externalId);
            return cmd.ExecuteScalar() != null;
        }
    }

    public List<TrackedMatch> GetTrackedMatches(string? game = null, int limit = 500)
    {
        lock (_lock)
        {
            var list = new List<TrackedMatch>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {MatchColumns} FROM tracked_matches
                {(string.IsNullOrWhiteSpace(game) ? "" : "WHERE game = $g")}
                ORDER BY started_at_utc DESC, created_at_utc DESC
                LIMIT $lim
                """;
            if (!string.IsNullOrWhiteSpace(game)) cmd.Parameters.AddWithValue("$g", game);
            cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 5000));
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadMatch(r));
            return list;
        }
    }

    public TrackedMatch? GetTrackedMatchById(string id)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {MatchColumns} FROM tracked_matches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadMatch(r) : null;
        }
    }

    public void UpdateTrackedMatch(TrackedMatch m)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE tracked_matches SET
                    session_id = $sid, mode = $mode, map = $map, agent = $agent,
                    kills = $k, deaths = $d, assists = $a, damage = $dmg,
                    placement = $pl, score = $score, win = $win,
                    duration_seconds = $dur, label = $label, notes = $notes, corrected = $corr,
                    extra_json = $extra, is_favorite = $fav
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", m.Id);
            cmd.Parameters.AddWithValue("$sid", string.IsNullOrWhiteSpace(m.SessionId) ? DBNull.Value : m.SessionId);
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
            cmd.Parameters.AddWithValue("$label", m.Label ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", m.Notes ?? string.Empty);
            cmd.Parameters.AddWithValue("$corr", m.Corrected ? 1 : 0);
            cmd.Parameters.AddWithValue("$extra", JsonSerializer.Serialize(m.Extra ?? new Dictionary<string, double>()));
            cmd.Parameters.AddWithValue("$fav", m.IsFavorite ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteTrackedMatch(string id)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tracked_matches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public int CountTrackedForSession(string sessionId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tracked_matches WHERE session_id = $sid";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public string? GetLastMatchAtUtc(string game)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MAX(created_at_utc) FROM tracked_matches WHERE game = $g";
            cmd.Parameters.AddWithValue("$g", game);
            return cmd.ExecuteScalar() as string;
        }
    }

    // ---------- Pending (delayed API matches) ----------

    public void UpsertPending(PendingTrackedMatch p)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tracked_pending (game, external_id, reason, attempts, next_try_utc, payload_json, created_at_utc)
                VALUES ($g, $e, $r, $a, $n, $p, $c)
                ON CONFLICT(game, external_id) DO UPDATE SET
                    reason = excluded.reason,
                    attempts = excluded.attempts,
                    next_try_utc = excluded.next_try_utc,
                    payload_json = excluded.payload_json
                """;
            cmd.Parameters.AddWithValue("$g", p.Game);
            cmd.Parameters.AddWithValue("$e", p.ExternalId);
            cmd.Parameters.AddWithValue("$r", p.Reason ?? string.Empty);
            cmd.Parameters.AddWithValue("$a", p.Attempts);
            cmd.Parameters.AddWithValue("$n", p.NextTryUtc);
            cmd.Parameters.AddWithValue("$p", p.PayloadJson ?? string.Empty);
            cmd.Parameters.AddWithValue("$c", string.IsNullOrWhiteSpace(p.CreatedAtUtc) ? DateTime.UtcNow.ToString("O") : p.CreatedAtUtc);
            cmd.ExecuteNonQuery();
        }
    }

    public List<PendingTrackedMatch> GetPending(string? game = null)
    {
        lock (_lock)
        {
            var list = new List<PendingTrackedMatch>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT game, external_id, reason, attempts, next_try_utc, payload_json, created_at_utc FROM tracked_pending" +
                              (string.IsNullOrWhiteSpace(game) ? "" : " WHERE game = $g") +
                              " ORDER BY next_try_utc ASC";
            if (!string.IsNullOrWhiteSpace(game)) cmd.Parameters.AddWithValue("$g", game);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new PendingTrackedMatch
                {
                    Game = r.GetString(0),
                    ExternalId = r.GetString(1),
                    Reason = r.GetString(2),
                    Attempts = r.GetInt32(3),
                    NextTryUtc = r.GetString(4),
                    PayloadJson = r.GetString(5),
                    CreatedAtUtc = r.GetString(6)
                });
            }
            return list;
        }
    }

    public bool PendingExists(string game, string externalId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM tracked_pending WHERE game = $g AND external_id = $e LIMIT 1";
            cmd.Parameters.AddWithValue("$g", game);
            cmd.Parameters.AddWithValue("$e", externalId);
            return cmd.ExecuteScalar() != null;
        }
    }

    public void DeletePending(string game, string externalId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tracked_pending WHERE game = $g AND external_id = $e";
            cmd.Parameters.AddWithValue("$g", game);
            cmd.Parameters.AddWithValue("$e", externalId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeletePendingForGame(string game)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tracked_pending WHERE game = $g";
            cmd.Parameters.AddWithValue("$g", game);
            cmd.ExecuteNonQuery();
        }
    }

    public int CountPending(string? game = null)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tracked_pending" + (string.IsNullOrWhiteSpace(game) ? "" : " WHERE game = $g");
            if (!string.IsNullOrWhiteSpace(game)) cmd.Parameters.AddWithValue("$g", game);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }
}
