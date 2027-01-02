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
    // auto | manual | safety | pre-update | backup
    public string Kind { get; set; } = "backup";
}

public sealed class BackupPreview
{
    public int Sessions { get; set; }
    public int Matches { get; set; }
    public int TrackedMatches { get; set; }
    public int Tournaments { get; set; }
    public int Clips { get; set; }
    public string ProfileName { get; set; } = string.Empty;
    public string LatestActivityUtc { get; set; } = string.Empty;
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

public sealed class OffPcBackupResult
{
    public bool Ok { get; set; }
    public string Folder { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public bool Verified { get; set; }
    public BackupPreview? Preview { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class OffPcBackupTestResult
{
    public bool Ok { get; set; }
    public string Folder { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public bool CopyVerified { get; set; }
    public bool IntegrityOk { get; set; }
    public BackupPreview? Preview { get; set; }
    public string Message { get; set; } = string.Empty;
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
    private readonly string _defaultBackupDir;
    private string _backupDir;
    private readonly object _gate = new();

    public string BackupDirectory => _backupDir;
    public string DefaultBackupDirectory => _defaultBackupDir;

    public DataSafetyService(DatabaseService db)
    {
        _db = db;
        _defaultBackupDir = Path.Combine(db.DataDirectory, "backups");
        _backupDir = _defaultBackupDir;
    }

    /// <summary>Uses a chosen backup folder, or the default folder when empty or invalid.</summary>
    public void SetBackupDirectory(string? folder)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                _backupDir = _defaultBackupDir;
                return;
            }
            try
            {
                var full = Path.GetFullPath(folder.Trim());
                Directory.CreateDirectory(full);
                _backupDir = full;
            }
            catch
            {
                _backupDir = _defaultBackupDir;
            }
        }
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
            : name.StartsWith("nexus-pre-update-", StringComparison.OrdinalIgnoreCase) ? "pre-update"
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
        BackupPreview? preview = null;
        try
        {
            if (check.ok && File.Exists(path))
            {
                info = DescribeFile(path);
                preview = ReadPreview(path);
            }
        }
        catch { }
        return new { ok = check.ok, valid = check.ok, message = check.message, path, backup = info, preview };
    }

    /// <summary>Reads a short summary of what a backup contains so the restore dialog can show it first.</summary>
    public static BackupPreview? ReadPreview(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            using var conn = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            conn.Open();
            var preview = new BackupPreview();
            int Count(string table)
            {
                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
                    var value = cmd.ExecuteScalar();
                    return value == null || value == DBNull.Value ? 0 : Convert.ToInt32(value);
                }
                catch { return 0; }
            }
            preview.Sessions = Count("sessions");
            preview.Matches = Count("matches");
            preview.TrackedMatches = Count("tracked_matches");
            preview.Tournaments = Count("tournaments");
            preview.Clips = Count("clips");
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT value FROM settings WHERE key = 'app_profile_v1'";
                var raw = cmd.ExecuteScalar() as string;
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("displayName", out var name))
                        preview.ProfileName = name.GetString() ?? string.Empty;
                }
            }
            catch { }
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT MAX(ts) FROM (SELECT MAX(started_at_utc) AS ts FROM sessions UNION ALL SELECT MAX(created_at_utc) AS ts FROM tracked_matches)";
                preview.LatestActivityUtc = cmd.ExecuteScalar() as string ?? string.Empty;
            }
            catch { }
            return preview;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Saves a verified database copy in a chosen folder outside the NEXUS data and backup folders
    /// (for example a USB drive or OneDrive). Existing external backups are never deleted.
    /// </summary>
    public OffPcBackupResult ExportOffPcBackup(string? folder)
    {
        var result = new OffPcBackupResult();
        var folderText = (folder ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(folderText))
        {
            result.Message = "Choose an off-PC backup folder first.";
            return result;
        }
        string fullFolder;
        try
        {
            fullFolder = Path.GetFullPath(folderText);
        }
        catch (Exception ex)
        {
            result.Message = "That folder path is not valid: " + ex.Message;
            return result;
        }
        result.Folder = fullFolder;
        if (IsUnder(fullFolder, _db.DataDirectory) || IsUnder(fullFolder, _backupDir) || IsUnder(fullFolder, _defaultBackupDir))
        {
            result.Message = "Choose a folder outside the NEXUS data and backup folders, such as a USB drive or OneDrive.";
            return result;
        }

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(fullFolder);
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var path = Path.Combine(fullFolder, $"nexus-offpc-{stamp}.db");
                var n = 2;
                while (File.Exists(path))
                    path = Path.Combine(fullFolder, $"nexus-offpc-{stamp}-{n++}.db");

                _db.BackupDatabase(path);
                var check = DatabaseService.ValidateDatabaseFile(path);
                if (!check.ok)
                {
                    TryDelete(path);
                    result.Message = "The off-PC backup did not pass validation: " + check.message;
                    return result;
                }
                var info = DescribeFile(path);
                result.Ok = true;
                result.Path = path;
                result.FileName = info.Name;
                result.CreatedAtUtc = info.CreatedAtUtc;
                result.SizeBytes = info.SizeBytes;
                result.Sha256 = Sha256File(path);
                result.Verified = true;
                result.Preview = ReadPreview(path);
                result.Message = $"Verified off-PC backup saved: {path}";
                return result;
            }
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = "Could not create the off-PC backup: " + ex.Message;
            return result;
        }
    }

    /// <summary>
    /// Tests the newest off-PC backup in a folder: checks its integrity, copies it to a temporary
    /// folder, verifies the copy hash and validates the restored copy without touching live data.
    /// </summary>
    public OffPcBackupTestResult TestOffPcBackup(string? folder)
    {
        var result = new OffPcBackupTestResult();
        var folderText = (folder ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(folderText))
        {
            result.Message = "Choose an off-PC backup folder first.";
            return result;
        }
        string fullFolder;
        try
        {
            fullFolder = Path.GetFullPath(folderText);
        }
        catch (Exception ex)
        {
            result.Message = "That folder path is not valid: " + ex.Message;
            return result;
        }
        result.Folder = fullFolder;
        if (!Directory.Exists(fullFolder))
        {
            result.Message = "That off-PC backup folder does not exist yet. Export a backup first.";
            return result;
        }

        string? source = null;
        try
        {
            source = Directory.GetFiles(fullFolder, "nexus-offpc-*.db")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (string.IsNullOrWhiteSpace(source))
            {
                result.Message = "No off-PC backup was found in that folder. Export a backup first.";
                return result;
            }

            var info = DescribeFile(source);
            result.Path = source;
            result.FileName = info.Name;
            result.SizeBytes = info.SizeBytes;
            result.Sha256 = Sha256File(source);

            var check = DatabaseService.ValidateDatabaseFile(source);
            result.IntegrityOk = check.ok;
            if (!check.ok)
            {
                result.Message = "The newest off-PC backup failed validation: " + check.message;
                return result;
            }

            var tempDir = Path.Combine(Path.GetTempPath(), "NEXUS-OffPcTest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                var restored = Path.Combine(tempDir, "restored.db");
                File.Copy(source, restored, overwrite: true);
                var copiedHash = Sha256File(restored);
                var copyCheck = DatabaseService.ValidateDatabaseFile(restored);
                result.CopyVerified = string.Equals(result.Sha256, copiedHash, StringComparison.OrdinalIgnoreCase) && copyCheck.ok;
                result.Preview = ReadPreview(restored);
                result.Ok = result.CopyVerified;
                result.Message = result.Ok
                    ? $"Test restore passed. {result.FileName} matches its checksum and contains {result.Preview?.Sessions ?? 0} session(s) and {result.Preview?.Matches ?? 0} match(es)."
                    : "Test restore failed: the restored copy did not match the backup.";
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = "Could not test the off-PC backup: " + ex.Message;
            return result;
        }
    }

    private static bool IsUnder(string path, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(fullFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
