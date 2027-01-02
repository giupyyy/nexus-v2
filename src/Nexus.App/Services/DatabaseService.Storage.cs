using Microsoft.Data.Sqlite;

namespace Nexus.App.Services;

public sealed partial class DatabaseService
{
    private void EnsureStorageMovesTable(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS storage_moves (
                id TEXT PRIMARY KEY,
                payload_json TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Saves a storage undo record and keeps only the newest 20 records.</summary>
    public void SaveStorageMove(string id, string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing storage move id.");
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureStorageMovesTable(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO storage_moves (id, payload_json, created_at_utc)
                VALUES ($id, $payload, $created)
                ON CONFLICT(id) DO UPDATE SET payload_json = excluded.payload_json, created_at_utc = excluded.created_at_utc
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$payload", payloadJson ?? "{}");
            cmd.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
            using var prune = conn.CreateCommand();
            prune.CommandText = "DELETE FROM storage_moves WHERE id NOT IN (SELECT id FROM storage_moves ORDER BY created_at_utc DESC, id DESC LIMIT 20)";
            prune.ExecuteNonQuery();
        }
    }

    public string? GetStorageMovePayload(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureStorageMovesTable(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM storage_moves WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var result = cmd.ExecuteScalar();
            return result == null || result == DBNull.Value ? null : Convert.ToString(result);
        }
    }

    public void DeleteStorageMove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        lock (_lock)
        {
            using var conn = OpenConnection();
            EnsureStorageMovesTable(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM storage_moves WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Updates session archive paths and match archive paths in one transaction (used by storage moves and Undo).</summary>
    public void ApplyStoragePaths(Dictionary<string, string> sessionPaths, Dictionary<string, string> matchPaths)
    {
        lock (_lock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (var kv in sessionPaths ?? new Dictionary<string, string>())
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE sessions SET archive_path = $p WHERE id = $id";
                cmd.Parameters.AddWithValue("$p", kv.Value ?? string.Empty);
                cmd.Parameters.AddWithValue("$id", kv.Key);
                cmd.ExecuteNonQuery();
            }
            foreach (var kv in matchPaths ?? new Dictionary<string, string>())
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE matches SET archived_file_path = $p WHERE id = $id";
                cmd.Parameters.AddWithValue("$p", kv.Value ?? string.Empty);
                cmd.Parameters.AddWithValue("$id", kv.Key);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
