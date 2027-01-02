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
    public bool IncludesClips { get; set; }
    public bool AutoSync { get; set; }
    public bool HasSynced { get; set; }
    public string LastSyncUtc { get; set; } = string.Empty;
    public int Sessions { get; set; }
    public int Replays { get; set; }
    public int Clips { get; set; }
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
    public int ClipsCopied { get; set; }
    public int ClipsSkipped { get; set; }
    public int TotalReplays { get; set; }
    public int TotalClips { get; set; }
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

public sealed class MirrorListResult
{
    public string Root { get; set; } = string.Empty;
    public string DefaultRoot { get; set; } = string.Empty;
    public bool RootExists { get; set; }
    public List<MirrorSessionGroup> Sessions { get; set; } = new();
    public List<MirrorEntry> Clips { get; set; } = new();
    public int TotalReplays { get; set; }
    public int TotalClips { get; set; }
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
/// Keeps a second copy of archived replay files (and, optionally, clips) in a separate folder.
/// When only Fortnite replays exist: Documents\Fortnite Replays Nexus\<session>\<file>.replay.
/// When replays from other games exist: Documents\Replays Nexus\<Game>\<session>\<file>.replay.
/// Source files are only read, never changed or deleted.
/// </summary>
public sealed class ReplayMirrorService
{
    public const string DefaultFolderName = "Fortnite Replays Nexus";
    public const string AllGamesFolderName = "Replays Nexus";
    private const string StatusFileName = ".nexus-mirror-status.json";
    private const string ClipsFolderName = "_Clips";
    private const string UnassignedFolderName = "_Unassigned";

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public ReplayMirrorService(DatabaseService db, SettingsService settings, ClipLibraryService clips)
    {
        _db = db;
        _settings = settings;
        _clips = clips;
    }

    /// <summary>Default mirror folder. Fortnite only: Documents\Fortnite Replays Nexus. Other games present: Documents\Replays Nexus.</summary>
    public string DefaultFolder => AutoRoot(_db.DataDirectory, HasOtherGameReplays(_db));

    /// <summary>The configured mirror folder, or the automatic default folder when empty.</summary>
    public string MirrorFolder => ResolveMirrorRoot(_db, _settings);

    public string GetDefaultFolder() => DefaultFolder;

    /// <summary>Returns the automatic root folder. Tests and temporary data folders stay under the data folder.</summary>
    public static string AutoRoot(string dataDirectory, bool allGames)
    {
        var leaf = allGames ? AllGamesFolderName : DefaultFolderName;
        // Tests and temporary data folders must never write into the real Documents folder.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NEXUS_DATA_DIR")))
            return Path.Combine(dataDirectory, leaf);
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs)) return Path.Combine(docs, leaf);
        }
        catch { }
        return Path.Combine(dataDirectory, leaf);
    }

    /// <summary>True when an existing archived replay belongs to a game other than Fortnite.</summary>
    public static bool HasOtherGameReplays(DatabaseService db)
    {
        var sessionById = db.GetSessions()
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var match in db.GetMatches())
        {
            var source = (match.ArchivedFilePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
            SessionRecord? session = null;
            if (!string.IsNullOrWhiteSpace(match.SessionId))
                sessionById.TryGetValue(match.SessionId!, out session);
            if (!IsFortniteGame(session?.Game)) return true;
        }
        return false;
    }

    /// <summary>Uses the saved folder unless it is one of the automatic default folders.</summary>
    public static string ResolveMirrorRoot(DatabaseService db, SettingsService settings)
        => ResolveMirrorRoot(db, settings, HasOtherGameReplays(db));

    private static string ResolveMirrorRoot(DatabaseService db, SettingsService settings, bool allGames)
    {
        var configured = (settings.Current.ReplayMirrorFolder ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                var full = Path.GetFullPath(configured);
                var fortniteDefault = Path.GetFullPath(AutoRoot(db.DataDirectory, allGames: false));
                var allGamesDefault = Path.GetFullPath(AutoRoot(db.DataDirectory, allGames: true));
                if (!SamePath(full, fortniteDefault) && !SamePath(full, allGamesDefault)) return full;
            }
            catch { return configured; }
        }
        return AutoRoot(db.DataDirectory, allGames);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static bool IsFortniteGame(string? game) =>
        string.Equals((game ?? string.Empty).Trim(), "fortnite", StringComparison.OrdinalIgnoreCase);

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
            IncludesClips = s.ReplayMirrorClips,
            AutoSync = s.ReplayMirrorAutoSync,
            HasSynced = persisted != null,
            LastSyncUtc = persisted?.SyncedAtUtc ?? string.Empty,
            Sessions = persisted?.Sessions ?? 0,
            Replays = persisted?.TotalReplays ?? 0,
            Clips = persisted?.TotalClips ?? 0,
            Errors = persisted?.Errors ?? 0,
            Message = persisted?.Message ?? string.Empty
        };
    }

    /// <summary>Copies replay files into per-session folders (and clips into _Clips). Unchanged copies are skipped.</summary>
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
                result.ErrorDetails.Add("Could not create the mirror folder: " + ex.Message);
                result.Message = "Could not create the mirror folder: " + ex.Message;
                return result;
            }

            var includeClips = _settings.Current.ReplayMirrorClips;
            var plan = BuildPlanItems(includeClips);
            var existing = plan.Where(i => File.Exists(i.SourcePath)).ToList();
            result.Sessions = existing.Where(i => i.Kind == "replay")
                .Select(i => i.FolderName)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            result.TotalReplays = existing.Count(i => i.Kind == "replay");
            result.TotalClips = existing.Count(i => i.Kind == "clip");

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
                            if (item.Kind == "clip") result.ClipsSkipped++; else result.ReplaysSkipped++;
                            continue;
                        }
                    }

                    var partPath = item.DestPath + ".part";
                    CopyReadOnly(item.SourcePath, partPath);
                    File.Move(partPath, item.DestPath, overwrite: true);
                    var copiedHash = ComputeSha256(item.DestPath);
                    if (!string.Equals(copiedHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The copy did not match the source file after copying.");

                    if (item.Kind == "clip") result.ClipsCopied++; else result.ReplaysCopied++;
                }
                catch (Exception ex)
                {
                    result.Errors++;
                    if (result.ErrorDetails.Count < 20)
                        result.ErrorDetails.Add($"{item.FileName}: {ex.Message}");
                }
            }

            result.Ok = result.Errors == 0;
            var copied = result.ReplaysCopied + result.ClipsCopied;
            var skipped = result.ReplaysSkipped + result.ClipsSkipped;
            result.Message = copied == 0 && result.Errors == 0
                ? (existing.Count == 0
                    ? "No archived replay files were found to copy yet."
                    : $"All copies are up to date. {skipped} file(s) unchanged.")
                : $"Copied {result.ReplaysCopied} replay(s) and {result.ClipsCopied} clip(s). {skipped} unchanged." +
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
            var plan = BuildPlanItems(_settings.Current.ReplayMirrorClips);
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
            var plan = BuildPlanItems(_settings.Current.ReplayMirrorClips);
            var candidates = plan.Where(i => File.Exists(i.DestPath))
                .OrderBy(i => i.Kind == "replay" ? 0 : 1)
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

    /// <summary>Lists what is actually inside the mirror folder: one group per session folder plus mirrored clips.</summary>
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
            var leafToSession = new Dictionary<string, SessionRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var session in sessions)
            {
                if (!folderMap.TryGetValue(session.Id, out var folder)) continue;
                if (!leafToSession.ContainsKey(folder)) leafToSession[folder] = session;
            }

            var plan = BuildPlanItems(includeClips: true);
            var planLookup = plan
                .GroupBy(i => i.DestPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var planDirLookup = plan
                .Where(i => i.Kind == "replay" && !string.IsNullOrWhiteSpace(i.FolderName))
                .GroupBy(i => Path.GetFullPath(Path.Combine(root, i.FolderName)), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            try
            {
                // Session folders sit directly under the root (Fortnite only) or under a game folder (other games present).
                var clipsPrefix = Path.GetFullPath(Path.Combine(root, ClipsFolderName))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var dirFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(root, "*.replay", SearchOption.AllDirectories))
                {
                    var full = Path.GetFullPath(file);
                    if (full.StartsWith(clipsPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var dir = Path.GetDirectoryName(full) ?? root;
                    if (!dirFiles.TryGetValue(dir, out var list)) dirFiles[dir] = list = new List<string>();
                    list.Add(full);
                }

                foreach (var pair in dirFiles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var dir = pair.Key;
                    var files = pair.Value.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    if (files.Count == 0) continue;
                    var folderName = Path.GetRelativePath(root, dir);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName == ".") folderName = Path.GetFileName(dir);

                    planDirLookup.TryGetValue(dir, out var planItem);
                    SessionRecord? session = null;
                    if (!string.IsNullOrWhiteSpace(planItem?.SessionId))
                        session = sessions.FirstOrDefault(s => string.Equals(s.Id, planItem.SessionId, StringComparison.OrdinalIgnoreCase));
                    if (session == null && leafToSession.TryGetValue(Path.GetFileName(dir), out var leafSession)) session = leafSession;
                    var sessionName = session?.Name ?? planItem?.SessionName ?? folderName;
                    var sessionId = session?.Id ?? planItem?.SessionId;
                    var group = new MirrorSessionGroup
                    {
                        SessionId = sessionId ?? string.Empty,
                        SessionName = sessionName,
                        FolderName = folderName,
                        FolderPath = dir
                    };
                    foreach (var file in files)
                    {
                        var fi = new FileInfo(file);
                        var sourcePath = planLookup.TryGetValue(fi.FullName, out var matchedPlan) ? matchedPlan.SourcePath : string.Empty;
                        group.Replays.Add(new MirrorEntry
                        {
                            Kind = "replay",
                            FileName = fi.Name,
                            Path = fi.FullName,
                            SourcePath = sourcePath,
                            SessionId = sessionId,
                            SessionName = sessionName,
                            SizeBytes = fi.Length,
                            Exists = true
                        });
                    }
                    result.TotalReplays += group.Replays.Count;
                    result.Sessions.Add(group);
                }

                var clipsRoot = Path.Combine(root, ClipsFolderName);
                if (Directory.Exists(clipsRoot))
                {
                    foreach (var file in Directory.EnumerateFiles(clipsRoot, "*.*", SearchOption.AllDirectories)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        var fi = new FileInfo(file);
                        if (fi.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                        var sourcePath = planLookup.TryGetValue(fi.FullName, out var planItem) ? planItem.SourcePath : string.Empty;
                        result.Clips.Add(new MirrorEntry
                        {
                            Kind = "clip",
                            FileName = fi.Name,
                            Path = fi.FullName,
                            SourcePath = sourcePath,
                            SessionName = Path.GetFileName(Path.GetDirectoryName(fi.FullName) ?? string.Empty),
                            SizeBytes = fi.Length,
                            Exists = true
                        });
                    }
                    result.TotalClips = result.Clips.Count;
                }
            }
            catch
            {
                // An unreadable mirror folder still returns any groups read before the error.
            }
            return result;
        }
    }

    /// <summary>Opens a replay or clip with the Windows default app (for example Fortnite for .replay files).</summary>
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

    private List<MirrorPlanItem> BuildPlanItems(bool includeClips)
    {
        var matches = _db.GetMatches();
        var sessions = _db.GetSessions();
        var folderMap = BuildSessionFolderMap(sessions);
        var sessionById = sessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        bool allGames = false;
        foreach (var match in matches)
        {
            var source = (match.ArchivedFilePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
            SessionRecord? session = null;
            if (!string.IsNullOrWhiteSpace(match.SessionId)) sessionById.TryGetValue(match.SessionId!, out session);
            if (!IsFortniteGame(session?.Game)) { allGames = true; break; }
        }

        var root = ResolveMirrorRoot(_db, _settings, allGames);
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
            var folder = allGames
                ? Path.Combine(GameFolderName(session?.Game), sessionFolder)
                : sessionFolder;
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

        if (includeClips)
        {
            foreach (var clip in _clips.GetAllWithSuggestions().OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase))
            {
                var source = (clip.FilePath ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(source)) continue;
                var fileName = Path.GetFileName(source);
                if (string.IsNullOrWhiteSpace(fileName)) continue;
                var group = SafeNameForPath(string.IsNullOrWhiteSpace(clip.FolderGroup) ? "Clips" : clip.FolderGroup, 90);
                var dest = UniqueDestination(Path.Combine(root, ClipsFolderName, group, SafeNameForPath(fileName, 160)), usedDest);
                items.Add(new MirrorPlanItem
                {
                    Kind = "clip",
                    SessionId = null,
                    SessionName = clip.FolderGroup ?? string.Empty,
                    FolderName = Path.Combine(ClipsFolderName, group),
                    FileName = Path.GetFileName(dest),
                    SourcePath = source,
                    DestPath = dest
                });
            }
        }
        return items;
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
