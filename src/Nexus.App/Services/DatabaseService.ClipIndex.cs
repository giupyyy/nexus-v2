using Microsoft.Data.Sqlite;
using Nexus.App.Models;

namespace Nexus.App.Services;

/// <summary>Stored local sound/motion analysis for one clip.</summary>
public sealed class ClipLocalAnalysis
{
    public string ClipId { get; set; } = string.Empty;
    public double MotionScore { get; set; }
    public double LoudnessScore { get; set; }
    public double HighlightScore { get; set; }
    public double? PeakSeconds { get; set; }
    public List<string> Reasons { get; set; } = new();
    public string AnalyzedAtUtc { get; set; } = string.Empty;
}

/// <summary>One text row indexed for local search (sidecar, manual transcript or local Whisper).</summary>
public sealed class ClipTextEntry
{
    public string ClipId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FolderGroup { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

public sealed partial class DatabaseService
{
    private void EnsureClipIndexSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS clip_local_analysis (
                clip_id TEXT PRIMARY KEY,
                motion_score REAL NOT NULL DEFAULT 0,
                loudness_score REAL NOT NULL DEFAULT 0,
                highlight_score REAL NOT NULL DEFAULT 0,
                peak_seconds REAL NULL,
                reasons_json TEXT NOT NULL DEFAULT '[]',
                analyzed_at_utc TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS clip_text_index (
                clip_id TEXT NOT NULL,
                source TEXT NOT NULL,
                text TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                PRIMARY KEY (clip_id, source)
            );

            CREATE INDEX IF NOT EXISTS idx_clip_text_index_clip ON clip_text_index(clip_id);
            """;
        cmd.ExecuteNonQuery();
    }

    private static List<string> ParseReasonsJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    public string GetClipTitle(string clipId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT title FROM clips WHERE id = $id LIMIT 1";
            cmd.Parameters.AddWithValue("$id", clipId);
            return cmd.ExecuteScalar() as string ?? string.Empty;
        }
    }

    public void UpdateClipTitle(string id, string? title)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET title = $title WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$title", (title ?? string.Empty).Trim());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Sets an automatic title only when the clip has no title yet.</summary>
    public bool SetClipTitleIfEmpty(string id, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET title = $title WHERE id = $id AND trim(COALESCE(title, '')) = ''";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$title", title.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Sets automatic tags only when the clip has no tags yet.</summary>
    public bool SetClipTagsIfEmpty(string id, string tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return false;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET tags = $tags WHERE id = $id AND trim(COALESCE(tags, '')) = ''";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$tags", tags.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void SaveClipAnalysis(string clipId, double motionScore, double loudnessScore, double highlightScore, double? peakSeconds, IEnumerable<string>? reasons)
    {
        lock (_lock)
        {
            var reasonList = (reasons ?? Array.Empty<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var reasonsJson = System.Text.Json.JsonSerializer.Serialize(reasonList);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO clip_local_analysis (clip_id, motion_score, loudness_score, highlight_score, peak_seconds, reasons_json, analyzed_at_utc)
                VALUES ($id, $motion, $loud, $score, $peak, $reasons, $at)
                ON CONFLICT(clip_id) DO UPDATE SET
                    motion_score = excluded.motion_score,
                    loudness_score = excluded.loudness_score,
                    highlight_score = excluded.highlight_score,
                    peak_seconds = excluded.peak_seconds,
                    reasons_json = excluded.reasons_json,
                    analyzed_at_utc = excluded.analyzed_at_utc
                """;
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.Parameters.AddWithValue("$motion", Math.Round(motionScore, 2));
            cmd.Parameters.AddWithValue("$loud", Math.Round(loudnessScore, 2));
            cmd.Parameters.AddWithValue("$score", Math.Round(highlightScore, 2));
            cmd.Parameters.AddWithValue("$peak", (object?)peakSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reasons", reasonsJson);
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public ClipLocalAnalysis? GetClipAnalysis(string clipId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT clip_id, motion_score, loudness_score, highlight_score, peak_seconds, reasons_json, analyzed_at_utc FROM clip_local_analysis WHERE clip_id = $id LIMIT 1";
            cmd.Parameters.AddWithValue("$id", clipId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new ClipLocalAnalysis
            {
                ClipId = r.GetString(0),
                MotionScore = r.GetDouble(1),
                LoudnessScore = r.GetDouble(2),
                HighlightScore = r.GetDouble(3),
                PeakSeconds = r.IsDBNull(4) ? null : r.GetDouble(4),
                Reasons = ParseReasonsJson(r.IsDBNull(5) ? null : r.GetString(5)),
                AnalyzedAtUtc = r.IsDBNull(6) ? string.Empty : r.GetString(6)
            };
        }
    }

    public Dictionary<string, ClipLocalAnalysis> GetAllClipAnalyses()
    {
        var map = new Dictionary<string, ClipLocalAnalysis>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT clip_id, motion_score, loudness_score, highlight_score, peak_seconds, reasons_json, analyzed_at_utc FROM clip_local_analysis";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = new ClipLocalAnalysis
                {
                    ClipId = r.GetString(0),
                    MotionScore = r.GetDouble(1),
                    LoudnessScore = r.GetDouble(2),
                    HighlightScore = r.GetDouble(3),
                    PeakSeconds = r.IsDBNull(4) ? null : r.GetDouble(4),
                    Reasons = ParseReasonsJson(r.IsDBNull(5) ? null : r.GetString(5)),
                    AnalyzedAtUtc = r.IsDBNull(6) ? string.Empty : r.GetString(6)
                };
                map[row.ClipId] = row;
            }
        }
        return map;
    }

    public void SaveClipText(string clipId, string source, string text)
    {
        if (string.IsNullOrWhiteSpace(clipId) || string.IsNullOrWhiteSpace(source)) return;
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            DeleteClipTextSource(clipId, source);
            return;
        }
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO clip_text_index (clip_id, source, text, updated_at_utc)
                VALUES ($id, $source, $text, $at)
                ON CONFLICT(clip_id, source) DO UPDATE SET
                    text = excluded.text,
                    updated_at_utc = excluded.updated_at_utc
                """;
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.Parameters.AddWithValue("$source", source.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue("$text", clean);
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteClipTextSource(string clipId, string source)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clip_text_index WHERE clip_id = $id AND source = $source";
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.Parameters.AddWithValue("$source", (source ?? string.Empty).Trim().ToLowerInvariant());
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearClipTextForClip(string clipId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clip_text_index WHERE clip_id = $id";
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<ClipTextEntry> GetClipTextEntries(string clipId)
    {
        var list = new List<ClipTextEntry>();
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT t.clip_id, COALESCE(c.file_name, ''), COALESCE(c.folder_group, ''), t.source, t.text, t.updated_at_utc
                FROM clip_text_index t
                LEFT JOIN clips c ON c.id = t.clip_id
                WHERE t.clip_id = $id
                ORDER BY CASE t.source WHEN 'manual' THEN 0 WHEN 'sidecar' THEN 1 ELSE 2 END, t.source
                """;
            cmd.Parameters.AddWithValue("$id", clipId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ClipTextEntry
                {
                    ClipId = r.GetString(0),
                    FileName = r.GetString(1),
                    FolderGroup = r.GetString(2),
                    Source = r.GetString(3),
                    Text = r.GetString(4),
                    UpdatedAtUtc = r.IsDBNull(5) ? string.Empty : r.GetString(5)
                });
            }
        }
        return list;
    }

    public List<ClipTextEntry> GetAllClipTextEntries()
    {
        var list = new List<ClipTextEntry>();
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT t.clip_id, COALESCE(c.file_name, ''), COALESCE(c.folder_group, ''), t.source, t.text, t.updated_at_utc
                FROM clip_text_index t
                JOIN clips c ON c.id = t.clip_id
                WHERE trim(t.text) <> ''
                ORDER BY t.updated_at_utc DESC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ClipTextEntry
                {
                    ClipId = r.GetString(0),
                    FileName = r.GetString(1),
                    FolderGroup = r.GetString(2),
                    Source = r.GetString(3),
                    Text = r.GetString(4),
                    UpdatedAtUtc = r.IsDBNull(5) ? string.Empty : r.GetString(5)
                });
            }
        }
        return list;
    }

    public bool HasClipText(string clipId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM clip_text_index WHERE clip_id = $id AND trim(text) <> ''";
            cmd.Parameters.AddWithValue("$id", clipId);
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }
    }

    /// <summary>Returns one tracked match by id (session link optional).</summary>
    public TrackedMatch? GetTrackedMatchById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
                       placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label, notes, corrected, created_at_utc, extra_json
                FROM tracked_matches
                WHERE id = $id
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new TrackedMatch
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
                CreatedAtUtc = r.IsDBNull(21) ? string.Empty : r.GetString(21),
                Extra = ParseExtraJson(r.IsDBNull(22) ? null : r.GetString(22))
            };
        }
    }

}
