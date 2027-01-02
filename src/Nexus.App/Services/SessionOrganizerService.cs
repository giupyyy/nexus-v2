using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Nexus.App.Services;

public sealed class SessionOrganizerResult
{
    public bool Ok { get; set; } = true;
    public string UndoId { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? TargetSessionId { get; set; }
    public string? NewSessionId { get; set; }
    public int MovedMatches { get; set; }
    public int MovedTracked { get; set; }
    public int MovedNotes { get; set; }
}

internal sealed class SessionOrganizerSessionRow
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string? TournamentId { get; set; }
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ArchivePath { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

internal sealed class SessionOrganizerItemRef
{
    public string Id { get; set; } = string.Empty;
    public string? SessionId { get; set; }
}

internal sealed class SessionOrganizerUndoPayload
{
    public List<SessionOrganizerSessionRow> Sessions { get; set; } = new();
    public List<SessionOrganizerItemRef> Matches { get; set; } = new();
    public List<SessionOrganizerItemRef> Tracked { get; set; } = new();
    public List<SessionOrganizerItemRef> Notes { get; set; } = new();
    public List<SessionOrganizerItemRef> Clips { get; set; } = new();
    public string? CreatedSessionId { get; set; }
}

/// <summary>
/// Merges, splits and moves session items. Every operation saves an undo snapshot in the same
/// transaction, so the change is all-or-nothing and can be reversed.
/// </summary>
public sealed class SessionOrganizerService
{
    private const int MaxSessionNameLength = 80;
    private readonly DatabaseService _db;

    public SessionOrganizerService(DatabaseService db)
    {
        _db = db;
    }

    public SessionOrganizerResult Merge(string sourceId, string targetId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId))
            throw new InvalidOperationException("Choose a session to merge.");
        if (string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose another session to merge into.");

        return _db.SessionToolsTransaction((conn, tx) =>
        {
            var source = ReadSession(conn, tx, sourceId) ?? throw new InvalidOperationException("Session was not found.");
            var target = ReadSession(conn, tx, targetId) ?? throw new InvalidOperationException("Target session was not found.");
            EnsureNotActive(source);
            EnsureNotActive(target);

            var undoId = NewUndoId();
            var payload = new SessionOrganizerUndoPayload();
            payload.Sessions.Add(source);
            payload.Sessions.Add(target);
            payload.Matches = ReadItemRefs(conn, tx, "matches", sourceId, null);
            payload.Tracked = ReadItemRefs(conn, tx, "tracked_matches", sourceId, null);
            payload.Notes = ReadItemRefs(conn, tx, "session_notes", sourceId, null);
            // Clips linked to the source session (or its matches) must follow the merge, not point at a deleted session.
            payload.Clips = ReadClipRefs(conn, tx, "session_id = $sid", ("$sid", sourceId));

            foreach (var item in payload.Matches) UpdateItemSession(conn, tx, "matches", item.Id, targetId);
            foreach (var item in payload.Tracked) UpdateItemSession(conn, tx, "tracked_matches", item.Id, targetId);
            foreach (var item in payload.Notes) UpdateItemSession(conn, tx, "session_notes", item.Id, targetId);
            Exec(conn, tx, "UPDATE clips SET session_id = $dest WHERE session_id = $src OR match_id IN (SELECT id FROM matches WHERE session_id = $dest) OR tracked_match_id IN (SELECT id FROM tracked_matches WHERE session_id = $dest)",
                ("$dest", targetId), ("$src", sourceId));
            Exec(conn, tx, "DELETE FROM sessions WHERE id = $id", ("$id", sourceId));
            InsertUndo(conn, tx, undoId, payload);

            return new SessionOrganizerResult
            {
                UndoId = undoId,
                TargetSessionId = targetId,
                MovedMatches = payload.Matches.Count,
                MovedTracked = payload.Tracked.Count,
                MovedNotes = payload.Notes.Count,
                Message = $"Merged \"{source.Name}\" into \"{target.Name}\"."
            };
        });
    }

    public SessionOrganizerResult MoveItems(
        string sourceId, string? targetId, string? newSessionName,
        IEnumerable<string>? matchIds, IEnumerable<string>? trackedIds)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            throw new InvalidOperationException("Session was not found.");
        var wantedMatches = CleanIds(matchIds);
        var wantedTracked = CleanIds(trackedIds);
        if (wantedMatches.Count == 0 && wantedTracked.Count == 0)
            throw new InvalidOperationException("Select at least one match to move.");

        return _db.SessionToolsTransaction((conn, tx) =>
        {
            var source = ReadSession(conn, tx, sourceId) ?? throw new InvalidOperationException("Session was not found.");
            EnsureNotActive(source);

            var payload = new SessionOrganizerUndoPayload();
            payload.Sessions.Add(source);
            SessionOrganizerSessionRow? existingTarget = null;
            string? createdId = null;
            string destinationName;

            if (!string.IsNullOrWhiteSpace(targetId))
            {
                if (string.Equals(targetId, sourceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Choose another session or create a new one.");
                existingTarget = ReadSession(conn, tx, targetId) ?? throw new InvalidOperationException("Target session was not found.");
                EnsureNotActive(existingTarget);
                payload.Sessions.Add(existingTarget);
                destinationName = existingTarget.Name;
            }
            else if (!string.IsNullOrWhiteSpace(newSessionName))
            {
                destinationName = CleanName(newSessionName);
                createdId = Guid.NewGuid().ToString("N");
                payload.CreatedSessionId = createdId;
            }
            else
            {
                throw new InvalidOperationException("Choose a target session or enter a new session name.");
            }

            var matchSet = new HashSet<string>(wantedMatches, StringComparer.OrdinalIgnoreCase);
            var trackedSet = new HashSet<string>(wantedTracked, StringComparer.OrdinalIgnoreCase);
            payload.Matches = wantedMatches.Count > 0 ? ReadItemRefs(conn, tx, "matches", sourceId, matchSet) : new List<SessionOrganizerItemRef>();
            payload.Tracked = wantedTracked.Count > 0 ? ReadItemRefs(conn, tx, "tracked_matches", sourceId, trackedSet) : new List<SessionOrganizerItemRef>();
            if (payload.Matches.Count + payload.Tracked.Count == 0)
                throw new InvalidOperationException("The selected matches are not in this session.");

            if (createdId != null) InsertCreatedSession(conn, tx, createdId, destinationName, source);
            var destinationId = createdId ?? existingTarget!.Id;
            payload.Clips = ReadClipsForMatchItems(conn, tx, payload.Matches.Select(m => m.Id), payload.Tracked.Select(t => t.Id));
            foreach (var item in payload.Matches) UpdateItemSession(conn, tx, "matches", item.Id, destinationId);
            foreach (var item in payload.Tracked) UpdateItemSession(conn, tx, "tracked_matches", item.Id, destinationId);
            MoveClipSession(conn, tx, payload.Clips, destinationId);
            var undoId = NewUndoId();
            InsertUndo(conn, tx, undoId, payload);

            var moved = payload.Matches.Count + payload.Tracked.Count;
            return new SessionOrganizerResult
            {
                UndoId = undoId,
                TargetSessionId = destinationId,
                NewSessionId = createdId,
                MovedMatches = payload.Matches.Count,
                MovedTracked = payload.Tracked.Count,
                Message = createdId != null
                    ? $"Moved {moved} match{(moved == 1 ? "" : "es")} to the new session \"{destinationName}\"."
                    : $"Moved {moved} match{(moved == 1 ? "" : "es")} to \"{destinationName}\"."
            };
        });
    }

    public SessionOrganizerResult Split(
        string sessionId, string? newName, IEnumerable<string>? matchIds, IEnumerable<string>? trackedIds)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new InvalidOperationException("Session was not found.");
        if (string.IsNullOrWhiteSpace(newName))
            throw new InvalidOperationException("Enter a name for the new session.");
        var wantedMatches = CleanIds(matchIds);
        var wantedTracked = CleanIds(trackedIds);
        if (wantedMatches.Count == 0 && wantedTracked.Count == 0)
            throw new InvalidOperationException("Select at least one match to split off.");

        var name = CleanName(newName);
        return _db.SessionToolsTransaction((conn, tx) =>
        {
            var source = ReadSession(conn, tx, sessionId) ?? throw new InvalidOperationException("Session was not found.");
            EnsureNotActive(source);

            var matchSet = new HashSet<string>(wantedMatches, StringComparer.OrdinalIgnoreCase);
            var trackedSet = new HashSet<string>(wantedTracked, StringComparer.OrdinalIgnoreCase);
            var payload = new SessionOrganizerUndoPayload();
            payload.Sessions.Add(source);
            payload.Matches = wantedMatches.Count > 0 ? ReadItemRefs(conn, tx, "matches", sessionId, matchSet) : new List<SessionOrganizerItemRef>();
            payload.Tracked = wantedTracked.Count > 0 ? ReadItemRefs(conn, tx, "tracked_matches", sessionId, trackedSet) : new List<SessionOrganizerItemRef>();
            if (payload.Matches.Count + payload.Tracked.Count == 0)
                throw new InvalidOperationException("The selected matches are not in this session.");

            var createdId = Guid.NewGuid().ToString("N");
            payload.CreatedSessionId = createdId;
            InsertCreatedSession(conn, tx, createdId, name, source);
            payload.Clips = ReadClipsForMatchItems(conn, tx, payload.Matches.Select(m => m.Id), payload.Tracked.Select(t => t.Id));
            foreach (var item in payload.Matches) UpdateItemSession(conn, tx, "matches", item.Id, createdId);
            foreach (var item in payload.Tracked) UpdateItemSession(conn, tx, "tracked_matches", item.Id, createdId);
            MoveClipSession(conn, tx, payload.Clips, createdId);
            var undoId = NewUndoId();
            InsertUndo(conn, tx, undoId, payload);

            var moved = payload.Matches.Count + payload.Tracked.Count;
            return new SessionOrganizerResult
            {
                UndoId = undoId,
                TargetSessionId = createdId,
                NewSessionId = createdId,
                MovedMatches = payload.Matches.Count,
                MovedTracked = payload.Tracked.Count,
                Message = $"Split {moved} match{(moved == 1 ? "" : "es")} into \"{name}\"."
            };
        });
    }

    public SessionOrganizerResult Undo(string undoId)
    {
        if (string.IsNullOrWhiteSpace(undoId))
            throw new InvalidOperationException("Nothing to undo.");
        var json = _db.GetSessionToolsUndo(undoId);
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Undo is no longer available.");
        SessionOrganizerUndoPayload? payload;
        try { payload = JsonSerializer.Deserialize<SessionOrganizerUndoPayload>(json); }
        catch { payload = null; }
        if (payload == null)
            throw new InvalidOperationException("Undo data is not valid.");

        return _db.SessionToolsTransaction((conn, tx) =>
        {
            foreach (var session in payload.Sessions) UpsertSession(conn, tx, session);
            foreach (var item in payload.Matches) UpdateItemSession(conn, tx, "matches", item.Id, item.SessionId);
            foreach (var item in payload.Tracked) UpdateItemSession(conn, tx, "tracked_matches", item.Id, item.SessionId);
            foreach (var item in payload.Notes) UpdateItemSession(conn, tx, "session_notes", item.Id, item.SessionId);
            foreach (var item in payload.Clips) UpdateClipSession(conn, tx, item.Id, item.SessionId);
            if (!string.IsNullOrWhiteSpace(payload.CreatedSessionId))
                Exec(conn, tx, "DELETE FROM sessions WHERE id = $id", ("$id", payload.CreatedSessionId));
            Exec(conn, tx, "DELETE FROM session_tools_undo WHERE id = $id", ("$id", undoId));

            return new SessionOrganizerResult
            {
                UndoId = undoId,
                MovedMatches = payload.Matches.Count,
                MovedTracked = payload.Tracked.Count,
                MovedNotes = payload.Notes.Count,
                Message = "Session changes undone."
            };
        });
    }

    // ---------- Transaction helpers ----------

    private static string NewUndoId() => "org-" + Guid.NewGuid().ToString("N");

    private static void InsertUndo(SqliteConnection conn, SqliteTransaction tx, string undoId, SessionOrganizerUndoPayload payload)
    {
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO session_tools_undo (id, payload_json, created_at_utc) VALUES ($id, $json, $at)";
            cmd.Parameters.AddWithValue("$id", undoId);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(payload));
            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        Exec(conn, tx,
            "DELETE FROM session_tools_undo WHERE id NOT IN (SELECT id FROM session_tools_undo ORDER BY created_at_utc DESC, rowid DESC LIMIT 20)");
    }

    private static SessionOrganizerSessionRow? ReadSession(SqliteConnection conn, SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, name, mode, tournament_id, started_at_utc, ended_at_utc, status,
                   archive_path, notes, game, source
            FROM sessions WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new SessionOrganizerSessionRow
        {
            Id = r.GetString(0),
            Name = r.GetString(1),
            Mode = r.GetString(2),
            TournamentId = r.IsDBNull(3) ? null : r.GetString(3),
            StartedAtUtc = r.GetString(4),
            EndedAtUtc = r.IsDBNull(5) ? null : r.GetString(5),
            Status = r.GetString(6),
            ArchivePath = r.GetString(7),
            Notes = r.GetString(8),
            Game = r.GetString(9),
            Source = r.GetString(10)
        };
    }

    private static List<SessionOrganizerItemRef> ReadItemRefs(
        SqliteConnection conn, SqliteTransaction tx, string table, string sessionId, HashSet<string>? requested)
    {
        EnsureItemTable(table);
        var rows = new List<SessionOrganizerItemRef>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT id, session_id FROM {table} WHERE session_id = $sid";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rows.Add(new SessionOrganizerItemRef
                {
                    Id = r.GetString(0),
                    SessionId = r.IsDBNull(1) ? null : r.GetString(1)
                });
            }
        }
        if (requested == null) return rows;
        var foundIds = new HashSet<string>(rows.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
        var missing = requested.Where(id => !foundIds.Contains(id)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("Some selected matches are not in this session.");
        return rows.Where(x => requested.Contains(x.Id)).ToList();
    }

    private static void InsertCreatedSession(
        SqliteConnection conn, SqliteTransaction tx, string id, string name, SessionOrganizerSessionRow source)
    {
        var now = DateTime.UtcNow.ToString("O");
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO sessions (id, name, mode, tournament_id, started_at_utc, ended_at_utc, status, archive_path, notes, game, source)
            VALUES ($id, $name, $mode, $tid, $now, $now, 'completed', '', '', $game, 'manual')
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$mode", source.Mode ?? string.Empty);
        cmd.Parameters.AddWithValue("$tid", (object?)source.TournamentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$game", source.Game ?? string.Empty);
        cmd.ExecuteNonQuery();
    }

    private static void UpsertSession(SqliteConnection conn, SqliteTransaction tx, SessionOrganizerSessionRow s)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO sessions (id, name, mode, tournament_id, started_at_utc, ended_at_utc, status, archive_path, notes, game, source)
            VALUES ($id, $name, $mode, $tid, $started, $ended, $status, $archive, $notes, $game, $source)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                mode = excluded.mode,
                tournament_id = excluded.tournament_id,
                started_at_utc = excluded.started_at_utc,
                ended_at_utc = excluded.ended_at_utc,
                status = excluded.status,
                archive_path = excluded.archive_path,
                notes = excluded.notes,
                game = excluded.game,
                source = excluded.source
            """;
        cmd.Parameters.AddWithValue("$id", s.Id);
        cmd.Parameters.AddWithValue("$name", s.Name ?? string.Empty);
        cmd.Parameters.AddWithValue("$mode", s.Mode ?? string.Empty);
        cmd.Parameters.AddWithValue("$tid", (object?)s.TournamentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$started", s.StartedAtUtc ?? string.Empty);
        cmd.Parameters.AddWithValue("$ended", (object?)s.EndedAtUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", s.Status ?? "completed");
        cmd.Parameters.AddWithValue("$archive", s.ArchivePath ?? string.Empty);
        cmd.Parameters.AddWithValue("$notes", s.Notes ?? string.Empty);
        cmd.Parameters.AddWithValue("$game", s.Game ?? string.Empty);
        cmd.Parameters.AddWithValue("$source", string.IsNullOrWhiteSpace(s.Source) ? "manual" : s.Source);
        cmd.ExecuteNonQuery();
    }

    private static void UpdateItemSession(SqliteConnection conn, SqliteTransaction tx, string table, string id, string? sessionId)
    {
        EnsureItemTable(table);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"UPDATE {table} SET session_id = $sid WHERE id = $id";
        cmd.Parameters.AddWithValue("$sid", string.IsNullOrWhiteSpace(sessionId) ? DBNull.Value : sessionId);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static void EnsureItemTable(string table)
    {
        if (table != "matches" && table != "tracked_matches" && table != "session_notes")
            throw new ArgumentException("Unsupported table: " + table);
    }

    private static List<SessionOrganizerItemRef> ReadClipRefs(
        SqliteConnection conn, SqliteTransaction tx, string whereSql, params (string Name, object? Value)[] args)
    {
        var rows = new List<SessionOrganizerItemRef>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT id, session_id FROM clips WHERE {whereSql}";
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new SessionOrganizerItemRef
            {
                Id = r.GetString(0),
                SessionId = r.IsDBNull(1) ? null : r.GetString(1)
            });
        }
        return rows;
    }

    private static List<SessionOrganizerItemRef> ReadClipsForMatchItems(
        SqliteConnection conn, SqliteTransaction tx, IEnumerable<string> matchIds, IEnumerable<string> trackedIds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in matchIds.Concat(trackedIds))
            if (!string.IsNullOrWhiteSpace(id)) ids.Add(id);
        if (ids.Count == 0) return new List<SessionOrganizerItemRef>();
        var rows = new List<SessionOrganizerItemRef>();
        foreach (var clip in _ReadAllClipRefs(conn, tx))
        {
            if (clip.MatchKey != null && ids.Contains(clip.MatchKey)) rows.Add(clip.Ref);
            else if (clip.TrackedKey != null && ids.Contains(clip.TrackedKey)) rows.Add(clip.Ref);
        }
        return rows;
    }

    private static List<(SessionOrganizerItemRef Ref, string? MatchKey, string? TrackedKey)> _ReadAllClipRefs(SqliteConnection conn, SqliteTransaction tx)
    {
        var rows = new List<(SessionOrganizerItemRef, string?, string?)>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, session_id, match_id, tracked_match_id FROM clips";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var item = new SessionOrganizerItemRef
            {
                Id = r.GetString(0),
                SessionId = r.IsDBNull(1) ? null : r.GetString(1)
            };
            rows.Add((item, r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }
        return rows;
    }

    private static void MoveClipSession(SqliteConnection conn, SqliteTransaction tx, List<SessionOrganizerItemRef> clips, string destinationId)
    {
        foreach (var clip in clips) UpdateClipSession(conn, tx, clip.Id, destinationId);
    }

    private static void UpdateClipSession(SqliteConnection conn, SqliteTransaction tx, string clipId, string? sessionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE clips SET session_id = $sid WHERE id = $id";
        cmd.Parameters.AddWithValue("$sid", string.IsNullOrWhiteSpace(sessionId) ? DBNull.Value : sessionId);
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.ExecuteNonQuery();
    }

    private static void Exec(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void EnsureNotActive(SessionOrganizerSessionRow session)
    {
        if (string.Equals(session.Status, "active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Stop the active session before changing its matches.");
    }

    private static string CleanName(string? name)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0) throw new InvalidOperationException("Enter a name for the new session.");
        if (clean.Length > MaxSessionNameLength) clean = clean[..MaxSessionNameLength].TrimEnd();
        return clean;
    }

    private static List<string> CleanIds(IEnumerable<string>? ids)
    {
        if (ids == null) return new List<string>();
        return ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
