using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.App.Models;

namespace Nexus.App.Services;

// ---------- Data-transfer shapes for the Data & Repair screen ----------

public sealed class BackupInfo
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    // auto | manual | safety | backup
    public string Kind { get; set; } = "backup";
}

public sealed class DeletedItemRecord
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string DeletedAtUtc { get; set; } = string.Empty;
}

public sealed class DeletedRestoreResult
{
    public bool Ok { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class DatabaseDiagnostics
{
    public bool IntegrityOk { get; set; }
    public string IntegrityText { get; set; } = string.Empty;
    public int ForeignKeyIssues { get; set; }
    public int Sessions { get; set; }
    public int Matches { get; set; }
    public int TrackedMatches { get; set; }
    public int Tournaments { get; set; }
    public int Clips { get; set; }
    public int DeletedItems { get; set; }
    public long DatabaseBytes { get; set; }
    public long WalBytes { get; set; }
}

public sealed class DatabaseRepairResult
{
    public bool Ok { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<string> Actions { get; set; } = new();
    public bool IntegrityOkAfter { get; set; }
    public string IntegrityTextAfter { get; set; } = string.Empty;
}

/// <summary>Writes unexpected errors to a local crash log shown in Data &amp; Repair.</summary>
public static class CrashLogger
{
    private static readonly object Gate = new();

    public static string LogDirectory => Path.Combine(DatabaseService.DefaultDataDirectory, "logs");
    public static string LogFilePath => Path.Combine(LogDirectory, "crash.log");

    public static void Log(string source, Exception ex) => LogMessage(source, ex.ToString());

    public static void LogMessage(string source, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}: {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch { }
    }

    public static string ReadTail(int maxLines = 200)
    {
        try
        {
            if (!File.Exists(LogFilePath)) return string.Empty;
            var lines = File.ReadLines(LogFilePath).TakeLast(Math.Clamp(maxLines, 1, 2000));
            return string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            return "Could not read crash log: " + ex.Message;
        }
    }

    public static long GetSizeBytes()
    {
        try { return File.Exists(LogFilePath) ? new FileInfo(LogFilePath).Length : 0; }
        catch { return 0; }
    }

    public static void Clear()
    {
        try
        {
            lock (Gate)
            {
                if (File.Exists(LogFilePath)) File.Delete(LogFilePath);
            }
        }
        catch { }
    }
}

/// <summary>
/// Data safety: automatic daily backups (keep 7), manual/safety backups,
/// validated restore and import/export of the whole database file.
/// </summary>
public sealed class DataSafetyService
{
    public const int AutoBackupKeep = 7;

    private readonly DatabaseService _db;
    private readonly string _backupDir;
    private readonly object _gate = new();

    public string BackupDirectory => _backupDir;

    public DataSafetyService(DatabaseService db)
    {
        _db = db;
        _backupDir = Path.Combine(db.DataDirectory, "backups");
    }

    /// <summary>Creates one automatic backup per day (first NEXUS start of the day), keeping the newest 7.</summary>
    public void EnsureAutoBackup()
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_backupDir);
                var today = DateTime.Now.ToString("yyyyMMdd");
                var autos = Directory.GetFiles(_backupDir, "nexus-auto-*.db");
                if (autos.Any(f => Path.GetFileName(f).StartsWith($"nexus-auto-{today}-", StringComparison.Ordinal))) return;
                var path = Path.Combine(_backupDir, $"nexus-auto-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                _db.BackupDatabase(path);
                PruneAutoBackups();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Automatic backup", ex);
        }
    }

    private void PruneAutoBackups()
    {
        var autos = Directory.GetFiles(_backupDir, "nexus-auto-*.db")
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var old in autos.Skip(AutoBackupKeep))
        {
            try { File.Delete(old); } catch { }
        }
    }

    public BackupInfo CreateBackup(string prefix = "manual")
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_backupDir);
            var safePrefix = string.IsNullOrWhiteSpace(prefix) ? "manual" : prefix.Trim().ToLowerInvariant();
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var path = Path.Combine(_backupDir, $"nexus-{safePrefix}-{stamp}.db");
            var n = 2;
            while (File.Exists(path))
                path = Path.Combine(_backupDir, $"nexus-{safePrefix}-{stamp}-{n++}.db");
            _db.BackupDatabase(path);
            if (safePrefix == "safety") PruneBackups("nexus-safety-*.db", 5);
            return DescribeFile(path);
        }
    }

    private void PruneBackups(string pattern, int keep)
    {
        try
        {
            var files = Directory.GetFiles(_backupDir, pattern)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var old in files.Skip(keep))
            {
                try { File.Delete(old); } catch { }
            }
        }
        catch { }
    }

    public List<BackupInfo> ListBackups()
    {
        try
        {
            if (!Directory.Exists(_backupDir)) return new List<BackupInfo>();
            return Directory.GetFiles(_backupDir, "nexus-*.db")
                .Select(DescribeFile)
                .OrderByDescending(b => b.CreatedAtUtc, StringComparer.Ordinal)
                .ToList();
        }
        catch
        {
            return new List<BackupInfo>();
        }
    }

    private static BackupInfo DescribeFile(string path)
    {
        var name = Path.GetFileName(path);
        var kind = name.StartsWith("nexus-auto-", StringComparison.OrdinalIgnoreCase) ? "auto"
            : name.StartsWith("nexus-manual-", StringComparison.OrdinalIgnoreCase) ? "manual"
            : name.StartsWith("nexus-safety-", StringComparison.OrdinalIgnoreCase) ? "safety"
            : "backup";
        long size = 0;
        DateTime created = DateTime.UtcNow;
        try
        {
            var fi = new FileInfo(path);
            size = fi.Length;
            created = fi.LastWriteTimeUtc;
        }
        catch { }
        return new BackupInfo
        {
            Name = name,
            Path = path,
            CreatedAtUtc = created.ToString("O"),
            SizeBytes = size,
            Kind = kind
        };
    }

    /// <summary>
    /// Restores a whole NEXUS database file (import/export or a saved backup).
    /// The file is validated first and the current database is saved as a safety backup.
    /// </summary>
    public object RestoreFromFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new InvalidOperationException("Choose a backup file to restore.");
        var fullSource = Path.GetFullPath(sourcePath);
        var fullDb = Path.GetFullPath(_db.DatabasePath);
        if (string.Equals(fullSource, fullDb, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That is the live database file, not a backup.");
        var check = DatabaseService.ValidateDatabaseFile(fullSource);
        if (!check.ok) throw new InvalidOperationException(check.message);

        string safetyPath;
        lock (_gate)
        {
            safetyPath = CreateBackup("safety").Path;
            SqliteConnection.ClearAllPools();
            File.Copy(fullSource, _db.DatabasePath, overwrite: true);
            TryDelete(_db.DatabasePath + "-wal");
            TryDelete(_db.DatabasePath + "-shm");
            _db.ReinitializeAfterRestore();
        }
        return new
        {
            ok = true,
            restoredFrom = fullSource,
            safetyBackup = safetyPath,
            message = "Database restored. Your previous data was saved as a safety backup."
        };
    }

    /// <summary>Validates a chosen file without restoring it (used by the import confirmation step).</summary>
    public object InspectBackupFile(string path)
    {
        var check = DatabaseService.ValidateDatabaseFile(path);
        BackupInfo? info = null;
        try
        {
            if (check.ok && File.Exists(path)) info = DescribeFile(path);
        }
        catch { }
        return new { ok = check.ok, valid = check.ok, message = check.message, path, backup = info };
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
