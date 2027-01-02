using Microsoft.Data.Sqlite;

namespace Nexus.App.Services;

public sealed class SavedViewRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string QueryJson { get; set; } = "{}";
    public string CreatedAtUtc { get; set; } = string.Empty;
}

/// <summary>Flat row read from tracked_matches for unified search.</summary>
public sealed class TrackedSearchRow
{
    public string Id { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string SessionName { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Map { get; set; } = string.Empty;
    public string Agent { get; set; } = string.Empty;
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? Damage { get; set; }
    public int? Placement { get; set; }
    public bool? Win { get; set; }
    public int? DurationSeconds { get; set; }
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public string Source { get; set; } = "auto";
    public string Label { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool Corrected { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
}

/// <summary>Flat row read from session_notes for unified search (table is optional).</summary>
public sealed class SessionNoteSearchRow
{
    public string Id { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
}

public sealed partial class DatabaseService
{
    private static void EnsureSearchSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS saved_views (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                query_json TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_saved_views_created ON saved_views(created_at_utc DESC);
            """;
        cmd.ExecuteNonQuery();
    }

    public List<SavedViewRecord> ListSavedViews()
    {
        lock (_lock)
        {
            var list = new List<SavedViewRecord>();
            using var conn = OpenConnection();
            EnsureSearchSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, query_json, created_at_utc FROM saved_views ORDER BY created_at_utc DESC, id DESC LIMIT 60";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SavedViewRecord
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    QueryJson = r.GetString(2),
                    CreatedAtUtc = r.GetString(3)
                });
            }
            return list;
        }
    }

    public SavedViewRecord SaveSavedView(string name, string queryJson)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length < 1 || clean.Length > 60)
            throw new InvalidOperationException("View name must be 1 to 60 characters.");
        var view = new SavedViewRecord
        {
            Id = "view-" + Guid.NewGuid().ToString("N"),
            Name = clean,
            QueryJson = string.IsNullOrWhiteSpace(queryJson) ? "{}" : queryJson,
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        };
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSearchSchema(conn);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO saved_views (id, name, query_json, created_at_utc) VALUES ($id, $name, $query, $created)";
                cmd.Parameters.AddWithValue("$id", view.Id);
                cmd.Parameters.AddWithValue("$name", view.Name);
                cmd.Parameters.AddWithValue("$query", view.QueryJson);
                cmd.Parameters.AddWithValue("$created", view.CreatedAtUtc);
                cmd.ExecuteNonQuery();
            }
            using (var prune = conn.CreateCommand())
            {
                prune.CommandText = "DELETE FROM saved_views WHERE id NOT IN (SELECT id FROM saved_views ORDER BY created_at_utc DESC, id DESC LIMIT 60)";
                prune.ExecuteNonQuery();
            }
        }
        return view;
    }

    public bool DeleteSavedView(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSearchSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM saved_views WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public List<TrackedSearchRow> SearchTrackedRows()
    {
        lock (_lock)
        {
            var list = new List<TrackedSearchRow>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT tm.id, tm.game, tm.external_id, tm.session_id, COALESCE(s.name, ''), tm.mode, tm.map, tm.agent,
                       tm.kills, tm.deaths, tm.assists, tm.damage, tm.placement, tm.win, tm.duration_seconds,
                       tm.started_at_utc, tm.ended_at_utc, tm.source, tm.label, tm.notes, tm.corrected,
                       tm.created_at_utc, tm.is_favorite
                FROM tracked_matches tm
                LEFT JOIN sessions s ON s.id = tm.session_id
                ORDER BY tm.started_at_utc DESC
                LIMIT 5000
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new TrackedSearchRow
                {
                    Id = r.GetString(0),
                    Game = r.GetString(1),
                    ExternalId = r.GetString(2),
                    SessionId = r.IsDBNull(3) ? null : r.GetString(3),
                    SessionName = r.GetString(4),
                    Mode = r.GetString(5),
                    Map = r.GetString(6),
                    Agent = r.GetString(7),
                    Kills = r.IsDBNull(8) ? null : r.GetInt32(8),
                    Deaths = r.IsDBNull(9) ? null : r.GetInt32(9),
                    Assists = r.IsDBNull(10) ? null : r.GetInt32(10),
                    Damage = r.IsDBNull(11) ? null : r.GetInt32(11),
                    Placement = r.IsDBNull(12) ? null : r.GetInt32(12),
                    Win = r.IsDBNull(13) ? null : r.GetInt32(13) != 0,
                    DurationSeconds = r.IsDBNull(14) ? null : r.GetInt32(14),
                    StartedAtUtc = r.GetString(15),
                    EndedAtUtc = r.IsDBNull(16) ? null : r.GetString(16),
                    Source = r.GetString(17),
                    Label = r.GetString(18),
                    Notes = r.GetString(19),
                    Corrected = r.GetInt32(20) != 0,
                    CreatedAtUtc = r.GetString(21),
                    IsFavorite = r.GetInt32(22) != 0
                });
            }
            return list;
        }
    }

    public List<SessionNoteSearchRow> SearchSessionNotes()
    {
        lock (_lock)
        {
            var list = new List<SessionNoteSearchRow>();
            try
            {
                using var conn = OpenConnection();
                using (var check = conn.CreateCommand())
                {
                    check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'session_notes'";
                    if (Convert.ToInt32(check.ExecuteScalar()) == 0) return list;
                }
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT n.id, n.session_id, n.text, n.created_at_utc, COALESCE(s.name, '')
                    FROM session_notes n
                    LEFT JOIN sessions s ON s.id = n.session_id
                    ORDER BY n.created_at_utc DESC
                    LIMIT 2000
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new SessionNoteSearchRow
                    {
                        Id = r.GetString(0),
                        SessionId = r.GetString(1),
                        Text = r.GetString(2),
                        CreatedAtUtc = r.GetString(3),
                        SessionName = r.GetString(4)
                    });
                }
            }
            catch
            {
                // A missing or older notes table must never break search for the other record types.
            }
            return list;
        }
    }
}
