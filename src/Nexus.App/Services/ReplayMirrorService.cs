using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class MirrorStatusInfo
{
    public string Folder { get; set; } = string.Empty;
    public string DefaultFolder { get; set; } = string.Empty;
    public bool FolderExists { get; set; }
    public bool AutoSync { get; set; }
    public bool HasSynced { get; set; }
    public string LastSyncUtc { get; set; } = string.Empty;
    public int Sessions { get; set; }
    public int Replays { get; set; }
    public int Errors { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class MirrorSyncResult
{
    public bool Ok { get; set; }
    public string Folder { get; set; } = string.Empty;
    public string SyncedAtUtc { get; set; } = string.Empty;
    public int Sessions { get; set; }
    public int ReplaysCopied { get; set; }
    public int ReplaysSkipped { get; set; }
    public int TotalReplays { get; set; }
    public int Errors { get; set; }
    public List<string> ErrorDetails { get; set; } = new();
    public string Message { get; set; } = string.Empty;
}

public sealed class MirrorEntry
{
    // replay | clip
    public string Kind { get; set; } = "replay";
    public string FileName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string SessionName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool Exists { get; set; } = true;
}

public sealed class MirrorSessionGroup
{
    public string SessionId { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public List<MirrorEntry> Replays { get; set; } = new();
}

public sealed class MirrorOrphanEntry
{
    public string FileName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

public sealed class MirrorListResult
{
    public string Root { get; set; } = string.Empty;
    public string DefaultRoot { get; set; } = string.Empty;
    public bool RootExists { get; set; }
    public List<MirrorSessionGroup> Sessions { get; set; } = new();
    public List<MirrorOrphanEntry> Orphans { get; set; } = new();
    public int TotalReplays { get; set; }
    public int OrphanCount { get; set; }
    public long OrphanBytes { get; set; }
}

public sealed class MirrorRemoveOrphansResult
{
    public bool Ok { get; set; }
    public int Removed { get; set; }
    public int Failed { get; set; }
    public long BytesFreed { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> Errors { get; set; } = new();
}

public sealed class MirrorVerifyItem
{
    // ok | missing | mismatch | source-missing
    public string Status { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string MirrorPath { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

public sealed class MirrorVerifyResult
{
    public bool Ok { get; set; }
    public int Checked { get; set; }
    public int OkCount { get; set; }
    public int MissingCount { get; set; }
    public int MismatchCount { get; set; }
    public int SourceMissingCount { get; set; }
    public List<MirrorVerifyItem> Items { get; set; } = new();
    public string Message { get; set; } = string.Empty;
}

public sealed class MirrorRestoreTestItem
{
    public string Kind { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string Detail { get; set; } = string.Empty;
}

public sealed class MirrorRestoreTestResult
{
    public bool Ok { get; set; }
    public int Tested { get; set; }
    public int Failed { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<MirrorRestoreTestItem> Details { get; set; } = new();
}

/// <summary>
/// Keeps a second copy of archived replay files in a separate folder.
/// Layout: Documents\Nexus Replays\<Game>\<session>\<file>.replay.
/// This folder holds replays only. Clips are never copied into it.
/// Source files are only read, never changed or deleted.
/// </summary>
public sealed class ReplayMirrorService : IDisposable
{
    public const string DefaultFolderName = "Nexus Replays";
    private const string LegacyFortniteFolderName = "Fortnite Replays Nexus";
    private const string LegacyReplaysFolderName = "Replays Nexus";
    private const string StatusFileName = ".nexus-mirror-status.json";
    private const string UnassignedFolderName = "_Unassigned";
    private const int SyncRetryCount = 3;

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    // Shared across service instances so background sync, UI sync and Health Fix never write the same folder at once.
    private static readonly object _gate = new();
    private readonly object _watchGate = new();
    private FileSystemWatcher? _archiveWatcher;
    private FileSystemWatcher? _mirrorWatcher;
    private System.Threading.Timer? _debounceTimer;
    private System.Threading.Timer? _watchRefreshTimer;
    private string _watchedArchive = string.Empty;
    private string _watchedMirror = string.Empty;
    private bool _watching;
    private bool _disposed;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public ReplayMirrorService(DatabaseService db, SettingsService settings, ClipLibraryService? clips = null)
    {
        _db = db;
        _settings = settings;
    }

    /// <summary>Default replay folder: Documents\Nexus Replays (or a folder inside the NEXUS data directory in isolated runs).</summary>
    public string DefaultFolder => AutoRoot(_db.DataDirectory);

    /// <summary>The configured mirror folder, or the automatic default folder when empty.</summary>
    public string MirrorFolder => ResolveMirrorRoot(_db, _settings);

    public string GetDefaultFolder() => DefaultFolder;

    /// <summary>Returns the automatic root folder. Tests and temporary data folders stay under the data folder.</summary>
    public static string AutoRoot(string dataDirectory) => AutoRootFor(dataDirectory, DefaultFolderName);

    private static string AutoRootFor(string dataDirectory, string folderName)
    {
        // Tests and temporary data folders must never write into the real Documents folder.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUS_DATA_DIR")))
            return Path.Combine(dataDirectory, folderName);
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs)) return Path.Combine(docs, folderName);
        }
        catch { }
        return Path.Combine(dataDirectory, folderName);
    }

    /// <summary>Uses the saved folder unless it is an automatic default folder from this or an older version.</summary>
    public static string ResolveMirrorRoot(DatabaseService db, SettingsService settings)
    {
        var configured = (settings.Current.ReplayMirrorFolder ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                var full = Path.GetFullPath(configured);
                foreach (var leaf in new[] { DefaultFolderName, LegacyFortniteFolderName, LegacyReplaysFolderName })
                {
                    if (SamePath(full, Path.GetFullPath(AutoRootFor(db.DataDirectory, leaf))))
                        return AutoRoot(db.DataDirectory);
                }
                return full;
            }
            catch { return configured; }
        }
        return AutoRoot(db.DataDirectory);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the current mirror summary and the last sync result.</summary>
    public MirrorStatusInfo GetStatus()
    {
        var root = MirrorFolder;
        var s = _settings.Current;
        var persisted = ReadPersistedStatus(root);
        return new MirrorStatusInfo
        {
            Folder = root,
            DefaultFolder = DefaultFolder,
            FolderExists = Directory.Exists(root),
            AutoSync = s.ReplayMirrorAutoSync,
            HasSynced = persisted != null,
            LastSyncUtc = persisted?.SyncedAtUtc ?? string.Empty,
            Sessions = persisted?.Sessions ?? 0,
            Replays = persisted?.TotalReplays ?? 0,
            Errors = persisted?.Errors ?? 0,
            Message = persisted?.Message ?? string.Empty
        };
    }

    /// <summary>Copies replay files into game and session folders. Clips are never copied here.</summary>
    public MirrorSyncResult SyncAll()
    {
        lock (_gate)
        {
            var root = MirrorFolder;
            var result = new MirrorSyncResult
            {
                Folder = root,
                SyncedAtUtc = DateTime.UtcNow.ToString("O")
            };
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (Exception ex)
            {
                result.Errors = 1;
                result.ErrorDetails.Add("Could not create the replay folder: " + ex.Message);
                result.Message = "Could not create the replay folder: " + ex.Message;
                return result;
            }

            try { MigrateLegacyAutoReplays(root); } catch { }
            var plan = BuildPlanItems();
            var existing = plan.Where(i => File.Exists(i.SourcePath)).ToList();
            result.Sessions = existing
                .Select(i => i.FolderName)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            result.TotalReplays = existing.Count;

            foreach (var item in existing)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(item.FolderName))
                        Directory.CreateDirectory(Path.GetDirectoryName(item.DestPath)!);

                    var sourceInfo = new FileInfo(item.SourcePath);
                    var sourceHash = ComputeSha256(item.SourcePath);
                    if (File.Exists(item.DestPath))
                    {
                        var destInfo = new FileInfo(item.DestPath);
                        if (destInfo.Length == sourceInfo.Length &&
                            string.Equals(ComputeSha256(item.DestPath), sourceHash, StringComparison.OrdinalIgnoreCase))
                        {
                            result.ReplaysSkipped++;
                            continue;
                        }
                    }

                    CopyPlanItem(item, sourceHash);
                    result.ReplaysCopied++;
                }
                catch (Exception ex)
                {
                    result.Errors++;
                    if (result.ErrorDetails.Count < 20)
                        result.ErrorDetails.Add($"{item.FileName}: {ex.Message}");
                }
            }

            result.Ok = result.Errors == 0;
            result.Message = result.ReplaysCopied == 0 && result.Errors == 0
                ? (existing.Count == 0
                    ? "No archived replay files were found to copy yet."
                    : $"All copies are up to date. {result.ReplaysSkipped} file(s) unchanged.")
                : $"Copied {result.ReplaysCopied} replay(s). {result.ReplaysSkipped} unchanged." +
                  (result.Errors > 0 ? $" {result.Errors} error(s)." : string.Empty);

            try
            {
                File.WriteAllText(Path.Combine(root, StatusFileName), JsonSerializer.Serialize(result, JsonOpts), new UTF8Encoding(false));
            }
            catch
            {
                // The copies are still valid even if the small status file cannot be written.
            }
            return result;
        }
    }

    /// <summary>Compares mirrored copies with their source files using size and SHA-256.</summary>
    public MirrorVerifyResult VerifyCopies()
    {
        lock (_gate)
        {
            var plan = BuildPlanItems();
            var result = new MirrorVerifyResult();
            foreach (var item in plan)
            {
                var sourceExists = File.Exists(item.SourcePath);
                var mirrorExists = File.Exists(item.DestPath);
                if (!sourceExists && !mirrorExists) continue;

                result.Checked++;
                if (sourceExists && !mirrorExists)
                {
                    result.MissingCount++;
                    result.Items.Add(new MirrorVerifyItem
                    {
                        Status = "missing",
                        Kind = item.Kind,
                        FileName = item.FileName,
                        MirrorPath = item.DestPath,
                        SourcePath = item.SourcePath,
                        Detail = "The mirrored copy is missing."
                    });
                    continue;
                }
                if (!sourceExists && mirrorExists)
                {
                    result.SourceMissingCount++;
                    result.Items.Add(new MirrorVerifyItem
                    {
                        Status = "source-missing",
                        Kind = item.Kind,
                        FileName = item.FileName,
                        MirrorPath = item.DestPath,
                        SourcePath = item.SourcePath,
                        Detail = "The source file is missing. The mirrored copy is still present."
                    });
                    continue;
                }

                try
                {
                    var sourceInfo = new FileInfo(item.SourcePath);
                    var mirrorInfo = new FileInfo(item.DestPath);
                    var same = sourceInfo.Length == mirrorInfo.Length &&
                        string.Equals(ComputeSha256(item.SourcePath), ComputeSha256(item.DestPath), StringComparison.OrdinalIgnoreCase);
                    if (same)
                    {
                        result.OkCount++;
                        result.Items.Add(new MirrorVerifyItem
                        {
                            Status = "ok",
                            Kind = item.Kind,
                            FileName = item.FileName,
                            MirrorPath = item.DestPath,
                            SourcePath = item.SourcePath,
                            Detail = "Copy matches the source file."
                        });
                    }
                    else
                    {
                        result.MismatchCount++;
                        result.Items.Add(new MirrorVerifyItem
                        {
                            Status = "mismatch",
                            Kind = item.Kind,
                            FileName = item.FileName,
                            MirrorPath = item.DestPath,
                            SourcePath = item.SourcePath,
                            Detail = "The mirrored copy does not match the source file."
                        });
                    }
                }
                catch (Exception ex)
                {
                    result.MismatchCount++;
                    result.Items.Add(new MirrorVerifyItem
                    {
                        Status = "mismatch",
                        Kind = item.Kind,
                        FileName = item.FileName,
                        MirrorPath = item.DestPath,
                        SourcePath = item.SourcePath,
                        Detail = "Could not compare files: " + ex.Message
                    });
                }
            }

            result.Ok = result.MissingCount == 0 && result.MismatchCount == 0;
            result.Message = result.Checked == 0
                ? "There are no mirrored files to check yet. Run Sync now first."
                : result.Ok
                    ? $"Verified {result.OkCount} copy(ies). All mirrored files match their sources." +
                      (result.SourceMissingCount > 0 ? $" {result.SourceMissingCount} source file(s) are missing, but the copies are safe." : string.Empty)
                    : $"{result.OkCount} OK, {result.MissingCount} missing, {result.MismatchCount} different.";
            return result;
        }
    }

    /// <summary>Copies up to 5 mirrored files to a temporary folder, checks their hashes and removes the test folder.</summary>
    public MirrorRestoreTestResult TestRestore()
    {
        lock (_gate)
        {
            var plan = BuildPlanItems();
            var candidates = plan.Where(i => File.Exists(i.DestPath))
                .Take(5)
                .ToList();
            var result = new MirrorRestoreTestResult();
            if (candidates.Count == 0)
            {
                result.Ok = false;
                result.Message = "No mirrored files were found. Run Sync now first.";
                return result;
            }

            var tempDir = Path.Combine(Path.GetTempPath(), "NEXUS-RestoreTest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                foreach (var item in candidates)
                {
                    var itemResult = new MirrorRestoreTestItem { Kind = item.Kind, FileName = item.FileName };
                    try
                    {
                        var restoredPath = Path.Combine(tempDir, $"{result.Tested + 1}_{item.FileName}");
                        File.Copy(item.DestPath, restoredPath, overwrite: true);
                        var mirrorHash = ComputeSha256(item.DestPath);
                        var restoredHash = ComputeSha256(restoredPath);
                        itemResult.Ok = string.Equals(mirrorHash, restoredHash, StringComparison.OrdinalIgnoreCase);
                        itemResult.Detail = itemResult.Ok ? "Restored copy matches the mirror." : "Restored copy hash differs from the mirror.";
                    }
                    catch (Exception ex)
                    {
                        itemResult.Ok = false;
                        itemResult.Detail = ex.Message;
                    }
                    result.Tested++;
                    if (!itemResult.Ok) result.Failed++;
                    result.Details.Add(itemResult);
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }

            result.Ok = result.Failed == 0 && result.Tested > 0;
            result.Message = result.Ok
                ? $"Test restore passed for {result.Tested} mirrored file(s)."
                : $"Test restore failed for {result.Failed} of {result.Tested} file(s).";
            return result;
        }
    }

    /// <summary>Lists the replay files inside the mirror folder, grouped by game and session folder, plus unused copies.</summary>
    public MirrorListResult ListMirror()
    {
        lock (_gate)
        {
            var root = MirrorFolder;
            var result = new MirrorListResult
            {
                Root = root,
                DefaultRoot = DefaultFolder,
                RootExists = Directory.Exists(root)
            };
            if (!result.RootExists) return result;

            var sessions = _db.GetSessions();
            var folderMap = BuildSessionFolderMap(sessions);
            var plan = BuildPlanItems();
            var planLookup = plan
                .GroupBy(i => Path.GetFullPath(i.DestPath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var directorySessions = new Dictionary<string, MirrorSessionGroup>(StringComparer.OrdinalIgnoreCase);

            try
            {
                // Every active session folder sits under its game folder: <root>\<Game>\<session>\<file>.replay.
                var files = Directory.EnumerateFiles(root, "*.replay", SearchOption.AllDirectories)
                    .Select(Path.GetFullPath)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (var full in files)
                {
                    var dir = Path.GetDirectoryName(full) ?? root;
                    var fi = new FileInfo(full);
                    if (!planLookup.TryGetValue(full, out var planItem))
                    {
                        result.Orphans.Add(new MirrorOrphanEntry
                        {
                            FileName = fi.Name,
                            Path = full,
                            FolderName = Path.GetRelativePath(root, dir),
                            SizeBytes = fi.Length
                        });
                        continue;
                    }

                    if (!directorySessions.TryGetValue(dir, out var group))
                    {
                        var folderName = Path.GetRelativePath(root, dir);
                        if (string.IsNullOrWhiteSpace(folderName) || folderName == ".") folderName = Path.GetFileName(dir);
                        SessionRecord? session = null;
                        if (!string.IsNullOrWhiteSpace(planItem.SessionId))
                            session = sessions.FirstOrDefault(s => string.Equals(s.Id, planItem.SessionId, StringComparison.OrdinalIgnoreCase));
                        var sessionName = session?.Name ?? planItem.SessionName ?? folderName;
                        var sessionId = session?.Id ?? planItem.SessionId;
                        group = new MirrorSessionGroup
                        {
                            SessionId = sessionId ?? string.Empty,
                            SessionName = sessionName,
                            FolderName = folderName,
                            FolderPath = dir
                        };
                        directorySessions[dir] = group;
                        result.Sessions.Add(group);
                    }
                    group.Replays.Add(new MirrorEntry
                    {
                        Kind = "replay",
                        FileName = fi.Name,
                        Path = full,
                        SourcePath = planItem.SourcePath,
                        SessionId = group.SessionId,
                        SessionName = group.SessionName,
                        SizeBytes = fi.Length,
                        Exists = true
                    });
                }
                result.TotalReplays = result.Sessions.Sum(g => g.Replays.Count);
                result.Sessions = result.Sessions
                    .OrderBy(g => g.FolderName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.Orphans = result.Orphans
                    .OrderBy(o => o.FolderName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(o => o.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.OrphanCount = result.Orphans.Count;
                result.OrphanBytes = result.Orphans.Sum(o => o.SizeBytes);
            }
            catch
            {
                // An unreadable mirror folder still returns any groups read before the error.
            }
            return result;
        }
    }

    /// <summary>Removes selected unused .replay copies inside the active mirror folder only. Sources are never touched.</summary>
    public MirrorRemoveOrphansResult RemoveOrphans(IEnumerable<string>? paths)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(MirrorFolder);
            var result = new MirrorRemoveOrphansResult();
            if (!Directory.Exists(root))
            {
                result.Ok = true;
                result.Message = "The replay folder does not exist yet.";
                return result;
            }
            var plan = BuildPlanItems();
            var active = new HashSet<string>(plan.Select(i => Path.GetFullPath(i.DestPath)), StringComparer.OrdinalIgnoreCase);
            var selected = (paths ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selected.Count == 0)
            {
                result.Ok = true;
                result.Message = "No unused copies were selected.";
                return result;
            }

            foreach (var input in selected)
            {
                try
                {
                    var full = Path.GetFullPath(input);
                    if (!IsInsideFolder(root, full))
                        throw new InvalidOperationException("The file is outside the replay folder.");
                    if (!string.Equals(Path.GetExtension(full), ".replay", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Only replay files can be removed here.");
                    if (active.Contains(full))
                        throw new InvalidOperationException("The file belongs to an active session and was kept.");
                    if (!File.Exists(full))
                        throw new FileNotFoundException("The unused copy was not found.");
                    var size = new FileInfo(full).Length;
                    File.Delete(full);
                    result.Removed++;
                    result.BytesFreed += size;
                    DeleteEmptyParentFolders(root, Path.GetDirectoryName(full));
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    if (result.Errors.Count < 20) result.Errors.Add(Path.GetFileName(input) + ": " + ex.Message);
                }
            }
            result.Ok = result.Failed == 0;
            result.Message = result.Removed == 0
                ? "No unused copies were removed. " + string.Join(" ", result.Errors.Take(3))
                : $"Removed {result.Removed} unused replay copy(ies). Freed {result.BytesFreed} bytes." +
                  (result.Failed > 0 ? $" {result.Failed} could not be removed." : string.Empty);
            return result;
        }
    }

    private static bool IsInsideFolder(string root, string full)
    {
        var relative = Path.GetRelativePath(root, full);
        return !string.IsNullOrWhiteSpace(relative) && relative != "." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relative.Equals("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static void DeleteEmptyParentFolders(string root, string? dir)
    {
        try
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (!string.IsNullOrWhiteSpace(dir))
            {
                var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase)) break;
                if (!IsInsideFolder(rootFull, full)) break;
                if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) break;
                Directory.Delete(full, false);
                dir = Path.GetDirectoryName(full);
            }
        }
        catch { }
    }

    /// <summary>Starts watching the archive and active replay folder. Changes trigger a debounced, safe sync.</summary>
    public void StartWatching()
    {
        lock (_watchGate)
        {
            if (_disposed || _watching) return;
            _watching = true;
            _debounceTimer = new System.Threading.Timer(_ => RunWatchSync(), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            _watchRefreshTimer = new System.Threading.Timer(_ => RefreshWatching(), null, 60000, 60000);
            RefreshWatchingLocked();
        }
    }

    /// <summary>Updates the watched paths after the folder settings change.</summary>
    public void RefreshWatching()
    {
        lock (_watchGate)
        {
            if (_disposed || !_watching) return;
            RefreshWatchingLocked();
        }
    }

    private void RefreshWatchingLocked()
    {
        if (!_watching || _disposed) return;
        string archive;
        string mirror;
        try { archive = ArchiveWatchFolder(); } catch { archive = string.Empty; }
        try { mirror = Path.GetFullPath(MirrorFolder); } catch { mirror = string.Empty; }
        EnsureWatcher(archive, ref _archiveWatcher, ref _watchedArchive);
        EnsureWatcher(mirror, ref _mirrorWatcher, ref _watchedMirror);
    }

    private string ArchiveWatchFolder()
    {
        var configured = (_settings.Current.ArchiveFolder ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(_db.DataDirectory, "Replays")
            : Path.GetFullPath(configured);
    }

    private void EnsureWatcher(string desiredPath, ref FileSystemWatcher? watcher, ref string watchedPath)
    {
        if (!Directory.Exists(desiredPath))
        {
            DisposeWatcher(ref watcher);
            watchedPath = string.Empty;
            return;
        }
        if (watcher != null && SamePath(desiredPath, watchedPath)) return;
        DisposeWatcher(ref watcher);
        watchedPath = string.Empty;
        try
        {
            var next = new FileSystemWatcher(desiredPath)
            {
                IncludeSubdirectories = true,
                Filter = "*.replay",
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName
            };
            next.Created += (_, _) => ScheduleWatchSync();
            next.Changed += (_, _) => ScheduleWatchSync();
            next.Deleted += (_, _) => ScheduleWatchSync();
            next.Renamed += (_, _) => ScheduleWatchSync();
            next.Error += (_, _) => RefreshWatching();
            next.EnableRaisingEvents = true;
            watcher = next;
            watchedPath = desiredPath;
        }
        catch
        {
            DisposeWatcher(ref watcher);
            watchedPath = string.Empty;
        }
    }

    private static void DisposeWatcher(ref FileSystemWatcher? watcher)
    {
        try
        {
            if (watcher != null)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
        }
        catch { }
        watcher = null;
    }

    private void ScheduleWatchSync()
    {
        lock (_watchGate)
        {
            if (_disposed || !_watching) return;
            if (!_settings.Current.ReplayMirrorAutoSync) return;
            try { _debounceTimer?.Change(2500, System.Threading.Timeout.Infinite); } catch { }
        }
    }

    private void RunWatchSync()
    {
        lock (_watchGate)
        {
            if (_disposed || !_watching || !_settings.Current.ReplayMirrorAutoSync) return;
        }
        try { SyncAll(); }
        catch (Exception ex) { CrashLogger.Log("Replay mirror watch sync", ex); }
    }

    public void Dispose()
    {
        lock (_watchGate)
        {
            if (_disposed) return;
            _disposed = true;
            _watching = false;
            try { _debounceTimer?.Dispose(); } catch { }
            _debounceTimer = null;
            try { _watchRefreshTimer?.Dispose(); } catch { }
            _watchRefreshTimer = null;
            DisposeWatcher(ref _archiveWatcher);
            DisposeWatcher(ref _mirrorWatcher);
            _watchedArchive = string.Empty;
            _watchedMirror = string.Empty;
        }
    }

    /// <summary>Opens a replay with the Windows default app (for example Fortnite for .replay files).</summary>
    public static object OpenWithShell(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("No replay file path was given.");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new InvalidOperationException("That replay file was not found.");
        try
        {
            Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Windows could not open this file. Make sure Fortnite or another app is set to open .replay files. " + ex.Message);
        }
        return new { ok = true, path = full };
    }

    /// <summary>Shows a replay or clip in File Explorer.</summary>
    public static object RevealInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("No replay file path was given.");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new InvalidOperationException("That file was not found.");
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not open File Explorer: " + ex.Message);
        }
        return new { ok = true, path = full };
    }

    private List<MirrorPlanItem> BuildPlanItems()
    {
        var matches = _db.GetMatches();
        var sessions = _db.GetSessions();
        var folderMap = BuildSessionFolderMap(sessions);
        var sessionById = sessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var root = ResolveMirrorRoot(_db, _settings);
        var usedDest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<MirrorPlanItem>();

        foreach (var match in matches.OrderBy(m => m.RecordedAtUtc, StringComparer.Ordinal).ThenBy(m => m.Id, StringComparer.Ordinal))
        {
            var source = (match.ArchivedFilePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source)) continue;
            var fileName = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            SessionRecord? session = null;
            if (!string.IsNullOrWhiteSpace(match.SessionId))
                sessionById.TryGetValue(match.SessionId!, out session);

            var sessionFolder = session != null && folderMap.TryGetValue(session.Id, out var mapped)
                ? mapped
                : UnassignedFolderName;
            var folder = Path.Combine(GameFolderName(session?.Game), sessionFolder);
            var dest = UniqueDestination(Path.Combine(root, folder, SafeNameForPath(fileName, 160)), usedDest);
            items.Add(new MirrorPlanItem
            {
                Kind = "replay",
                SessionId = session?.Id ?? match.SessionId,
                SessionName = session?.Name ?? match.SessionName ?? string.Empty,
                FolderName = folder,
                FileName = Path.GetFileName(dest),
                SourcePath = source,
                DestPath = dest
            });
        }

        return items;
    }

    /// <summary>Moves replay copies from old automatic replay folders into the new game/session layout.</summary>
    private void MigrateLegacyAutoReplays(string root)
    {
        if (!SamePath(root, AutoRoot(_db.DataDirectory))) return;
        var parent = Path.GetDirectoryName(root);
        if (string.IsNullOrWhiteSpace(parent)) return;
        var sessions = _db.GetSessions();
        var folderMap = BuildSessionFolderMap(sessions);
        var leafToGame = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
        {
            if (!folderMap.TryGetValue(session.Id, out var leaf)) continue;
            if (!leafToGame.ContainsKey(leaf)) leafToGame[leaf] = GameFolderName(session.Game);
        }
        MigrateLegacyRoot(Path.Combine(parent, LegacyFortniteFolderName), root, leafToGame, flatFortniteLayout: true);
        MigrateLegacyRoot(Path.Combine(parent, LegacyReplaysFolderName), root, leafToGame, flatFortniteLayout: false);
    }

    private static void MigrateLegacyRoot(string legacyRoot, string root, Dictionary<string, string> leafToGame, bool flatFortniteLayout)
    {
        if (!Directory.Exists(legacyRoot) || SamePath(legacyRoot, root)) return;
        try
        {
            var files = Directory.EnumerateFiles(legacyRoot, "*.replay", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(legacyRoot, file);
                string targetRelative;
                if (!flatFortniteLayout)
                {
                    targetRelative = relative;
                }
                else
                {
                    var parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3)
                    {
                        targetRelative = relative;
                    }
                    else if (parts.Length == 2)
                    {
                        var game = leafToGame.TryGetValue(parts[0], out var mapped) ? mapped : "Fortnite";
                        targetRelative = Path.Combine(game, relative);
                    }
                    else
                    {
                        targetRelative = Path.Combine("Fortnite", UnassignedFolderName, parts.Length == 1 ? parts[0] : Path.GetFileName(file));
                    }
                }

                var dest = Path.Combine(root, targetRelative);
                try
                {
                    if (File.Exists(dest))
                    {
                        var sameSize = new FileInfo(dest).Length == new FileInfo(file).Length;
                        if (sameSize && string.Equals(ComputeSha256(dest), ComputeSha256(file), StringComparison.OrdinalIgnoreCase))
                            File.Delete(file);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Move(file, dest);
                }
                catch { }
            }
            var statusFile = Path.Combine(legacyRoot, StatusFileName);
            try { if (File.Exists(statusFile)) File.Delete(statusFile); } catch { }
            DeleteEmptyFolders(legacyRoot);
        }
        catch { }
    }

    private static void DeleteEmptyFolders(string dir)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(dir))
                DeleteEmptyFolders(sub);
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, false);
        }
        catch { }
    }

    private static string GameFolderName(string? game) => (game ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "" or "general" => "General",
        "fortnite" => "Fortnite",
        "valorant" => "Valorant",
        "cs2" => "Counter-Strike 2",
        "lol" => "League of Legends",
        "dota2" => "Dota 2",
        "pubg" => "PUBG",
        "rocketleague" => "Rocket League",
        _ => SafeNameForPath(string.IsNullOrWhiteSpace(game) ? "Other" : game, 90)
    };

    private static Dictionary<string, string> BuildSessionFolderMap(List<SessionRecord> sessions)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions
                     .OrderBy(s => ParseUtc(s.StartedAtUtc) ?? DateTime.MinValue)
                     .ThenBy(s => s.Id, StringComparer.OrdinalIgnoreCase))
        {
            var baseName = SessionFolderName(session);
            var name = baseName;
            if (used.Contains(name))
            {
                var suffix = string.IsNullOrWhiteSpace(session.Id)
                    ? Guid.NewGuid().ToString("N")[..6]
                    : session.Id[..Math.Min(6, session.Id.Length)];
                name = SafeNameForPath($"{baseName}_{suffix}", 90);
            }
            var n = 2;
            while (used.Contains(name))
            {
                name = SafeNameForPath($"{baseName}_{n}", 90);
                n++;
            }
            used.Add(name);
            if (!string.IsNullOrWhiteSpace(session.Id)) map[session.Id] = name;
        }
        return map;
    }

    private static string SessionFolderName(SessionRecord session)
    {
        if (!string.IsNullOrWhiteSpace(session.ArchivePath))
        {
            var leaf = Path.GetFileName(session.ArchivePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(leaf)) return SafeNameForPath(leaf, 90);
        }
        var started = ParseUtc(session.StartedAtUtc);
        var stamp = started.HasValue ? started.Value.ToString("yyyy-MM-dd_HH-mm-ss") : "session";
        var idPart = string.IsNullOrWhiteSpace(session.Id)
            ? string.Empty
            : "_" + session.Id[..Math.Min(6, session.Id.Length)];
        return SafeNameForPath($"{stamp}_{session.Name}{idPart}", 90);
    }

    private static string UniqueDestination(string path, HashSet<string> used)
    {
        if (used.Add(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var n = 2;
        while (true)
        {
            var candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (used.Add(candidate)) return candidate;
            n++;
        }
    }

    private static string SafeNameForPath(string? name, int maxLength)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? string.Empty).Trim()
            .Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch)
            .ToArray());
        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        if (cleaned.Length > maxLength) cleaned = cleaned[..maxLength].Trim().TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "Session" : cleaned;
    }

    private static DateTime? ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt.ToUniversalTime()
            : null;
    }

    private static string ComputeSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    private static void CopyPlanItem(MirrorPlanItem item, string sourceHash)
    {
        var partPath = item.DestPath + ".part";
        Exception? last = null;
        for (var attempt = 1; attempt <= SyncRetryCount; attempt++)
        {
            try
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                CopyReadOnly(item.SourcePath, partPath);
                File.Move(partPath, item.DestPath, overwrite: true);
                var copiedHash = ComputeSha256(item.DestPath);
                if (!string.Equals(copiedHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The copy did not match the source file after copying.");
                return;
            }
            catch (IOException ex) { last = ex; }
            catch (UnauthorizedAccessException ex) { last = ex; }
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            if (attempt < SyncRetryCount)
            {
                try { System.Threading.Thread.Sleep(attempt == 1 ? 150 : 450); } catch { }
            }
        }
        throw new IOException(last?.Message ?? "Could not copy the replay file after retries.", last);
    }

    private static void CopyReadOnly(string sourcePath, string destPath)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    private static MirrorSyncResult? ReadPersistedStatus(string root)
    {
        try
        {
            var path = Path.Combine(root, StatusFileName);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<MirrorSyncResult>(File.ReadAllText(path), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private sealed class MirrorPlanItem
    {
        public string Kind { get; set; } = "replay";
        public string? SessionId { get; set; }
        public string SessionName { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string SourcePath { get; set; } = string.Empty;
        public string DestPath { get; set; } = string.Empty;
    }
}
