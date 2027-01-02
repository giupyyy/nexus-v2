using System.IO;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class StorageSessionUsage
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string StartedAtUtc { get; set; } = string.Empty;
    public string ArchivePath { get; set; } = string.Empty;
    public int FileCount { get; set; }
    public long ReplayBytes { get; set; }
    public bool HasFolder { get; set; }
    public int MissingFiles { get; set; }
}

public sealed class StorageOverview
{
    public string ArchivePath { get; set; } = string.Empty;
    public long ArchiveBytes { get; set; }
    public int ArchiveFiles { get; set; }
    public string ClipsPath { get; set; } = string.Empty;
    public long ClipsBytes { get; set; }
    public int ClipsFiles { get; set; }
    public string BackupsPath { get; set; } = string.Empty;
    public long BackupsBytes { get; set; }
    public int BackupsFiles { get; set; }
    public string MirrorPath { get; set; } = string.Empty;
    public long MirrorBytes { get; set; }
    public int MirrorFiles { get; set; }
    public long DatabaseBytes { get; set; }
    public long TotalBytes { get; set; }
    public int SessionCount { get; set; }
    public int ReplayFileCount { get; set; }
    public long ReplayBytes { get; set; }
    public List<StorageSessionUsage> Sessions { get; set; } = new();
    public string GeneratedAtUtc { get; set; } = string.Empty;
}

public sealed class StorageMoveFile
{
    public string OldPath { get; set; } = string.Empty;
    public string NewPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool Exists { get; set; }
}

public sealed class StorageMovePlanSession
{
    public string SessionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string OldArchivePath { get; set; } = string.Empty;
    public string NewArchivePath { get; set; } = string.Empty;
    public bool FolderWillMove { get; set; }
    public List<StorageMoveFile> Files { get; set; } = new();
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class StorageMovePreview
{
    public bool Ok { get; set; } = true;
    public List<StorageMovePlanSession> Sessions { get; set; } = new();
    public int TotalFiles { get; set; }
    public int ExistingFiles { get; set; }
    public long TotalBytes { get; set; }
    public string TargetFolder { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class StorageMoveResult
{
    public bool Ok { get; set; }
    public string UndoId { get; set; } = string.Empty;
    public int MovedSessions { get; set; }
    public int MovedFiles { get; set; }
    public long MovedBytes { get; set; }
    public string TargetFolder { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Shows disk use for replay archives, clips, backups and the mirror, and moves selected
/// session replay files to a chosen folder (with DB path updates and Undo). Files are never deleted.
/// </summary>
public sealed class StorageService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly DataSafetyService _dataSafety;

    public StorageService(DatabaseService db, SettingsService settings, DataSafetyService dataSafety)
    {
        _db = db;
        _settings = settings;
        _dataSafety = dataSafety;
    }

    // ---------- Overview ----------

    public StorageOverview Overview()
    {
        var settings = _settings.Current;
        var archive = string.IsNullOrWhiteSpace(settings.ArchiveFolder)
            ? Path.Combine(_db.DataDirectory, "Replays")
            : settings.ArchiveFolder;
        var (archiveBytes, archiveFiles) = DirSize(archive);
        var clipsDirs = (settings.ClipFolders ?? new List<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        long clipsBytes = 0;
        int clipsFiles = 0;
        foreach (var dir in clipsDirs)
        {
            var (b, f) = DirSize(dir);
            clipsBytes += b;
            clipsFiles += f;
        }
        var backups = _dataSafety.BackupDirectory;
        var (backupsBytes, backupsFiles) = DirSize(backups);
        var mirror = ResolveMirrorFolder(settings);
        var (mirrorBytes, mirrorFiles) = DirSize(mirror);
        long dbBytes = 0;
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var p = _db.DatabasePath + suffix;
                if (File.Exists(p)) dbBytes += new FileInfo(p).Length;
            }
            catch { }
        }

        var overview = new StorageOverview
        {
            ArchivePath = archive,
            ArchiveBytes = archiveBytes,
            ArchiveFiles = archiveFiles,
            ClipsPath = string.Join("; ", clipsDirs),
            ClipsBytes = clipsBytes,
            ClipsFiles = clipsFiles,
            BackupsPath = backups,
            BackupsBytes = backupsBytes,
            BackupsFiles = backupsFiles,
            MirrorPath = mirror,
            MirrorBytes = mirrorBytes,
            MirrorFiles = mirrorFiles,
            DatabaseBytes = dbBytes,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O")
        };

        var sessions = _db.GetSessions();
        overview.SessionCount = sessions.Count;
        foreach (var session in sessions)
        {
            var matches = _db.GetMatches(session.Id);
            var usage = new StorageSessionUsage
            {
                Id = session.Id,
                Name = session.Name,
                Game = session.Game,
                StartedAtUtc = session.StartedAtUtc,
                ArchivePath = session.ArchivePath,
                HasFolder = !string.IsNullOrWhiteSpace(session.ArchivePath) && Directory.Exists(session.ArchivePath),
                MissingFiles = matches.Count(m => string.IsNullOrWhiteSpace(m.ArchivedFilePath) || !File.Exists(m.ArchivedFilePath))
            };
            if (usage.HasFolder)
            {
                var (b, f) = DirSize(session.ArchivePath);
                usage.ReplayBytes = b;
                usage.FileCount = f;
            }
            else
            {
                var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in matches)
                {
                    if (string.IsNullOrWhiteSpace(m.ArchivedFilePath) || !File.Exists(m.ArchivedFilePath)) continue;
                    if (!unique.Add(m.ArchivedFilePath)) continue;
                    try
                    {
                        usage.ReplayBytes += new FileInfo(m.ArchivedFilePath).Length;
                        usage.FileCount++;
                    }
                    catch { }
                }
            }
            overview.ReplayBytes += usage.ReplayBytes;
            overview.ReplayFileCount += usage.FileCount;
            overview.Sessions.Add(usage);
        }
        overview.Sessions = overview.Sessions
            .OrderByDescending(s => s.ReplayBytes)
            .ThenByDescending(s => s.StartedAtUtc, StringComparer.Ordinal)
            .Take(30)
            .ToList();
        overview.TotalBytes = archiveBytes + clipsBytes + backupsBytes + mirrorBytes + dbBytes;
        return overview;
    }

    private string ResolveMirrorFolder(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.ReplayMirrorFolder)) return settings.ReplayMirrorFolder.Trim();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUS_DATA_DIR")))
            return Path.Combine(_db.DataDirectory, "Fortnite Replays Nexus");
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(string.IsNullOrWhiteSpace(docs) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : docs,
            "Fortnite Replays Nexus");
    }

    private static (long Bytes, int Files) DirSize(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return (0, 0);
        long bytes = 0;
        int files = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                try { bytes += new FileInfo(file).Length; files++; } catch { }
            }
        }
        catch { }
        return (bytes, files);
    }

    // ---------- Move plan / preview ----------

    public StorageMovePreview PreviewMove(IEnumerable<string>? sessionIds, string? targetFolder = "")
    {
        var plan = BuildPlan(sessionIds, targetFolder, requireTargetFolder: false);
        var preview = new StorageMovePreview
        {
            TotalFiles = 0,
            ExistingFiles = 0,
            TotalBytes = 0,
            TargetFolder = plan.TargetFolder,
            Message = plan.Sessions.Count == 0
                ? "Select at least one session with replay files."
                : $"Move {plan.Sessions.Sum(s => s.FileCount)} file(s) from {plan.Sessions.Count} session(s)."
        };
        foreach (var s in plan.Sessions)
        {
            preview.Sessions.Add(s);
            preview.TotalFiles += s.FileCount;
            preview.TotalBytes += s.TotalBytes;
            preview.ExistingFiles += s.Files.Count(f => f.Exists);
        }
        return preview;
    }

    private sealed class MovePlan
    {
        public string TargetFolder { get; set; } = string.Empty;
        public List<StorageMovePlanSession> Sessions { get; set; } = new();
        public StorageUndoPayload Undo { get; set; } = new();
    }

    public sealed class StorageUndoPayload
    {
        public List<PathMove> Folders { get; set; } = new();
        public List<PathMove> Files { get; set; } = new();
        public List<SessionPathChange> Sessions { get; set; } = new();
        public List<MatchPathChange> Matches { get; set; } = new();
        public int TotalFiles { get; set; }
        public long TotalBytes { get; set; }
    }

    public sealed class PathMove
    {
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
    }

    public sealed class SessionPathChange
    {
        public string Id { get; set; } = string.Empty;
        public string OldPath { get; set; } = string.Empty;
        public string NewPath { get; set; } = string.Empty;
    }

    public sealed class MatchPathChange
    {
        public string Id { get; set; } = string.Empty;
        public string OldPath { get; set; } = string.Empty;
        public string NewPath { get; set; } = string.Empty;
    }

    private MovePlan BuildPlan(IEnumerable<string>? sessionIds, string? targetFolder, bool requireTargetFolder)
    {
        var ids = (sessionIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0) throw new InvalidOperationException("Select at least one session.");
        var targetText = (targetFolder ?? string.Empty).Trim();
        if (requireTargetFolder && string.IsNullOrWhiteSpace(targetText))
            throw new InvalidOperationException("Choose a destination folder first.");
        var targetRoot = string.IsNullOrWhiteSpace(targetText) ? string.Empty : Path.GetFullPath(targetText);
        var allSessions = _db.GetSessions();
        var usedLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new MovePlan { TargetFolder = targetRoot };

        foreach (var id in ids)
        {
            var session = allSessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Session was not found: {id}");
            var oldFolder = string.IsNullOrWhiteSpace(session.ArchivePath) ? string.Empty : SafeFullPath(session.ArchivePath);
            var leafBase = LeafName(oldFolder, session.Name);
            var leaf = MakeUniqueLeaf(targetRoot, leafBase, oldFolder, usedLeaves, considerDisk: requireTargetFolder);
            usedLeaves.Add(leaf);
            var destFolder = string.IsNullOrWhiteSpace(targetRoot) ? leaf : Path.Combine(targetRoot, leaf);
            if (!string.IsNullOrWhiteSpace(oldFolder) && PathsEqual(oldFolder, destFolder))
                throw new InvalidOperationException($"The chosen folder is already the archive folder for {session.Name}.");

            var matches = _db.GetMatches(session.Id);
            var oldFolderExists = !string.IsNullOrWhiteSpace(oldFolder) && Directory.Exists(oldFolder);
            var planSession = new StorageMovePlanSession
            {
                SessionId = session.Id,
                Name = session.Name,
                Game = session.Game,
                OldArchivePath = session.ArchivePath ?? string.Empty,
                NewArchivePath = destFolder,
                FolderWillMove = oldFolderExists
            };

            var change = new SessionPathChange
            {
                Id = session.Id,
                OldPath = session.ArchivePath ?? string.Empty,
                NewPath = destFolder
            };
            plan.Undo.Sessions.Add(change);

            var seenOldFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (oldFolderExists)
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(oldFolder, "*", options))
                {
                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { }
                    var rel = Path.GetRelativePath(oldFolder, file);
                    planSession.Files.Add(new StorageMoveFile
                    {
                        OldPath = file,
                        NewPath = Path.Combine(destFolder, rel),
                        SizeBytes = size,
                        Exists = true
                    });
                    seenOldFiles.Add(Path.GetFullPath(file));
                    planSession.FileCount++;
                    planSession.TotalBytes += size;
                }
            }

            foreach (var match in matches)
            {
                var oldPath = (match.ArchivedFilePath ?? string.Empty).Trim();
                string newPath;
                if (!string.IsNullOrWhiteSpace(oldPath) && oldFolderExists && IsUnder(oldPath, oldFolder))
                {
                    newPath = Path.Combine(destFolder, Path.GetRelativePath(oldFolder, oldPath));
                }
                else if (!string.IsNullOrWhiteSpace(oldPath) && oldFolderExists)
                {
                    // File lives outside the session folder: move it separately into the session destination.
                    newPath = UniqueFilePath(Path.Combine(destFolder, Path.GetFileName(oldPath)), oldPath);
                    if (File.Exists(oldPath) && seenOldFiles.Add(Path.GetFullPath(oldPath)))
                    {
                        long size = 0;
                        try { size = new FileInfo(oldPath).Length; } catch { }
                        planSession.Files.Add(new StorageMoveFile { OldPath = oldPath, NewPath = newPath, SizeBytes = size, Exists = true });
                        planSession.FileCount++;
                        planSession.TotalBytes += size;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(oldPath) && !oldFolderExists)
                {
                    if (IsUnder(oldPath, oldFolder))
                    {
                        newPath = Path.Combine(destFolder, Path.GetRelativePath(oldFolder, oldPath));
                        if (File.Exists(oldPath) && seenOldFiles.Add(Path.GetFullPath(oldPath)))
                        {
                            long size = 0;
                            try { size = new FileInfo(oldPath).Length; } catch { }
                            planSession.Files.Add(new StorageMoveFile { OldPath = oldPath, NewPath = newPath, SizeBytes = size, Exists = true });
                            planSession.FileCount++;
                            planSession.TotalBytes += size;
                        }
                    }
                    else if (File.Exists(oldPath))
                    {
                        newPath = UniqueFilePath(Path.Combine(destFolder, Path.GetFileName(oldPath)), oldPath);
                        if (seenOldFiles.Add(Path.GetFullPath(oldPath)))
                        {
                            long size = 0;
                            try { size = new FileInfo(oldPath).Length; } catch { }
                            planSession.Files.Add(new StorageMoveFile { OldPath = oldPath, NewPath = newPath, SizeBytes = size, Exists = true });
                            planSession.FileCount++;
                            planSession.TotalBytes += size;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    continue;
                }
                plan.Undo.Matches.Add(new MatchPathChange { Id = match.Id, OldPath = oldPath, NewPath = newPath });
            }

            if (oldFolderExists && !string.IsNullOrWhiteSpace(oldFolder))
                plan.Undo.Folders.Add(new PathMove { From = oldFolder, To = destFolder });

            // Files that are not inside the folder being moved must be moved one by one.
            foreach (var f in planSession.Files)
            {
                if (oldFolderExists && IsUnder(f.OldPath, oldFolder)) continue;
                plan.Undo.Files.Add(new PathMove { From = f.OldPath, To = f.NewPath });
            }

            plan.Undo.TotalFiles += planSession.FileCount;
            plan.Undo.TotalBytes += planSession.TotalBytes;
            plan.Sessions.Add(planSession);
        }
        return plan;
    }

    // ---------- Move / Undo ----------

    public StorageMoveResult MoveSessions(IEnumerable<string>? sessionIds, string? targetFolder)
    {
        var plan = BuildPlan(sessionIds, targetFolder, requireTargetFolder: true);
        var targetRoot = plan.TargetFolder;
        Directory.CreateDirectory(targetRoot);

        var movedFolders = new List<PathMove>();
        var movedFiles = new List<PathMove>();
        try
        {
            foreach (var f in plan.Undo.Folders)
            {
                if (!Directory.Exists(f.From)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(f.To) ?? targetRoot);
                MoveDirectoryRobust(f.From, f.To);
                movedFolders.Add(f);
            }
            foreach (var f in plan.Undo.Files)
            {
                if (!File.Exists(f.From)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(f.To) ?? targetRoot);
                MoveFileRobust(f.From, f.To);
                movedFiles.Add(f);
            }

            var sessionPaths = plan.Undo.Sessions.ToDictionary(s => s.Id, s => s.NewPath, StringComparer.OrdinalIgnoreCase);
            var matchPaths = plan.Undo.Matches.ToDictionary(m => m.Id, m => m.NewPath, StringComparer.OrdinalIgnoreCase);
            _db.ApplyStoragePaths(sessionPaths, matchPaths);

            var undoId = Guid.NewGuid().ToString("N");
            _db.SaveStorageMove(undoId, JsonSerializer.Serialize(plan.Undo, JsonOpts));
            return new StorageMoveResult
            {
                Ok = true,
                UndoId = undoId,
                MovedSessions = plan.Sessions.Count,
                MovedFiles = plan.Undo.TotalFiles,
                MovedBytes = plan.Undo.TotalBytes,
                TargetFolder = targetRoot,
                Message = $"Moved {plan.Undo.TotalFiles} file(s) from {plan.Sessions.Count} session(s) to {targetRoot}."
            };
        }
        catch (Exception ex)
        {
            // Roll back whatever already moved so a failed move leaves the archive as it was.
            try
            {
                foreach (var f in movedFiles.AsEnumerable().Reverse())
                    if (File.Exists(f.To) && !File.Exists(f.From)) MoveFileRobust(f.To, f.From);
                foreach (var f in movedFolders.AsEnumerable().Reverse())
                    if (Directory.Exists(f.To) && !Directory.Exists(f.From)) MoveDirectoryRobust(f.To, f.From);
            }
            catch { }
            throw new InvalidOperationException("Could not move the selected replay files. Nothing was changed. " + ex.Message);
        }
    }

    public StorageMoveResult UndoMove(string undoId)
    {
        if (string.IsNullOrWhiteSpace(undoId)) throw new InvalidOperationException("Missing undo id.");
        var json = _db.GetStorageMovePayload(undoId);
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("This move can no longer be undone.");
        var payload = JsonSerializer.Deserialize<StorageUndoPayload>(json, JsonOpts)
            ?? throw new InvalidOperationException("The undo record is damaged.");

        // Validate first, so a partial undo is not applied.
        foreach (var f in payload.Folders)
        {
            if (Directory.Exists(f.To) && Directory.Exists(f.From))
                throw new InvalidOperationException($"Cannot undo: the original folder already exists ({f.From}).");
        }
        foreach (var f in payload.Files)
        {
            if (File.Exists(f.To) && File.Exists(f.From))
                throw new InvalidOperationException($"Cannot undo: a file already exists at {f.From}.");
        }

        foreach (var f in payload.Files.AsEnumerable().Reverse())
        {
            if (!File.Exists(f.To) || File.Exists(f.From)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f.From) ?? Path.GetPathRoot(f.From) ?? "");
            MoveFileRobust(f.To, f.From);
        }
        foreach (var f in payload.Folders.AsEnumerable().Reverse())
        {
            if (!Directory.Exists(f.To) || Directory.Exists(f.From)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f.From) ?? Path.GetPathRoot(f.From) ?? "");
            MoveDirectoryRobust(f.To, f.From);
        }

        var sessionPaths = payload.Sessions.ToDictionary(s => s.Id, s => s.OldPath ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        var matchPaths = payload.Matches.ToDictionary(m => m.Id, m => m.OldPath ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        _db.ApplyStoragePaths(sessionPaths, matchPaths);
        _db.DeleteStorageMove(undoId);
        return new StorageMoveResult
        {
            Ok = true,
            MovedSessions = payload.Sessions.Count,
            MovedFiles = payload.TotalFiles,
            MovedBytes = payload.TotalBytes,
            Message = $"Moved {payload.TotalFiles} file(s) back to their original folders."
        };
    }

    // ---------- Helpers ----------

    private static string LeafName(string oldFolder, string sessionName)
    {
        if (!string.IsNullOrWhiteSpace(oldFolder))
        {
            var leaf = Path.GetFileName(oldFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(leaf)) return leaf;
        }
        return SafeName(sessionName);
    }

    private static string SafeName(string name)
    {
        var raw = string.IsNullOrWhiteSpace(name) ? "Session" : name.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var safe = new string(chars).Trim().TrimEnd('.');
        if (safe.Length > 80) safe = safe[..80].Trim();
        return string.IsNullOrWhiteSpace(safe) ? "Session" : safe;
    }

    private static string MakeUniqueLeaf(string targetRoot, string baseLeaf, string oldFolder, HashSet<string> used, bool considerDisk)
    {
        var leaf = baseLeaf;
        for (var n = 2; n < 500; n++)
        {
            if (!used.Contains(leaf))
            {
                var candidate = string.IsNullOrWhiteSpace(targetRoot) ? leaf : Path.Combine(targetRoot, leaf);
                if (!considerDisk || !Directory.Exists(candidate) || PathsEqual(candidate, oldFolder)) return leaf;
            }
            leaf = $"{baseLeaf} ({n})";
        }
        return $"{baseLeaf} ({Guid.NewGuid():N})";
    }

    private static string UniqueFilePath(string desired, string oldPath)
    {
        if (PathsEqual(desired, oldPath) || !File.Exists(desired)) return desired;
        var dir = Path.GetDirectoryName(desired) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(desired);
        var ext = Path.GetExtension(desired);
        for (var n = 2; n < 500; n++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private static bool PathsEqual(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return string.Equals(
            SafeFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            SafeFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnder(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
        var fullPath = SafeFullPath(path);
        var fullFolder = SafeFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.StartsWith(fullFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || fullPath.StartsWith(fullFolder + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase);
    }

    private static void MoveFileRobust(string from, string to)
    {
        try
        {
            File.Move(from, to);
            return;
        }
        catch (IOException)
        {
            // Cross-volume moves: copy, verify the size, then remove the source.
            var length = new FileInfo(from).Length;
            File.Copy(from, to, overwrite: false);
            if (!File.Exists(to) || new FileInfo(to).Length != length)
                throw new IOException($"Could not verify the copied file at {to}.");
            File.Delete(from);
        }
    }

    private static void MoveDirectoryRobust(string from, string to)
    {
        try
        {
            Directory.Move(from, to);
            return;
        }
        catch (IOException)
        {
            // Cross-volume moves: copy the whole folder, verify every file, then remove the source folder.
        }
        Directory.CreateDirectory(to);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var copied = new List<(string Source, string Target)>();
        foreach (var sourceFile in Directory.EnumerateFiles(from, "*", options))
        {
            var rel = Path.GetRelativePath(from, sourceFile);
            var targetFile = Path.Combine(to, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile) ?? to);
            File.Copy(sourceFile, targetFile, overwrite: false);
            copied.Add((sourceFile, targetFile));
        }
        foreach (var (sourceFile, targetFile) in copied)
        {
            if (!File.Exists(targetFile) || new FileInfo(targetFile).Length != new FileInfo(sourceFile).Length)
                throw new IOException($"Could not verify the copied file at {targetFile}.");
        }
        Directory.Delete(from, recursive: true);
    }
}
