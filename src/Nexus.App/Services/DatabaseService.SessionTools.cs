using Microsoft.Data.Sqlite;

namespace Nexus.App.Services;

public sealed class SessionNoteRow
{
    public string Id { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
}

public sealed partial class DatabaseService
{
    private static void EnsureSessionToolsSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        // session_notes has no foreign key on purpose: deleting a session can be undone, and the
        // notes must come back with it. Orphaned note rows are harmless and never shown.
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS session_notes (
                id TEXT PRIMARY KEY,
                session_id TEXT NOT NULL,
                text TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_session_notes_session
                ON session_notes(session_id, created_at_utc);

            CREATE TABLE IF NOT EXISTS session_tools_undo (
                id TEXT PRIMARY KEY,
                payload_json TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_session_tools_undo_created
                ON session_tools_undo(created_at_utc DESC);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Runs a session-tools action inside one SQLite transaction under the database lock.</summary>
    public T SessionToolsTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> action)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var tx = conn.BeginTransaction();
            var result = action(conn, tx);
            tx.Commit();
            return result;
        }
    }

    public List<SessionNoteRow> GetSessionNotes(string sessionId)
    {
        lock (_lock)
        {
            var list = new List<SessionNoteRow>();
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, session_id, text, created_at_utc FROM session_notes WHERE session_id = $sid ORDER BY created_at_utc ASC, rowid ASC";
            cmd.Parameters.AddWithValue("$sid", sessionId ?? string.Empty);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SessionNoteRow
                {
                    Id = r.GetString(0),
                    SessionId = r.GetString(1),
                    Text = r.GetString(2),
                    CreatedAtUtc = r.GetString(3)
                });
            }
            return list;
        }
    }

    public SessionNoteRow InsertSessionNote(string sessionId, string text)
    {
        var row = new SessionNoteRow
        {
            Id = "note-" + Guid.NewGuid().ToString("N"),
            SessionId = sessionId ?? string.Empty,
            Text = text ?? string.Empty,
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        };
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO session_notes (id, session_id, text, created_at_utc) VALUES ($id, $sid, $text, $at)";
            cmd.Parameters.AddWithValue("$id", row.Id);
            cmd.Parameters.AddWithValue("$sid", row.SessionId);
            cmd.Parameters.AddWithValue("$text", row.Text);
            cmd.Parameters.AddWithValue("$at", row.CreatedAtUtc);
            cmd.ExecuteNonQuery();
        }
        return row;
    }

    public bool DeleteSessionNote(string id)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM session_notes WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id ?? string.Empty);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public string? GetSessionToolsUndo(string undoId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM session_tools_undo WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", undoId ?? string.Empty);
            return cmd.ExecuteScalar() as string;
        }
    }

    public bool DeleteSessionToolsUndo(string undoId)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureSessionToolsSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM session_tools_undo WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", undoId ?? string.Empty);
            return cmd.ExecuteNonQuery() > 0;
        }
    }
}
