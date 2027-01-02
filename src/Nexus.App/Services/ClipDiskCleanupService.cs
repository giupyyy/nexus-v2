using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ClipRecycleExtraInfo
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FolderGroup { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool SafeToRecycle { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class ClipRecyclePreviewResult
{
    public bool Ok { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string KeepClipId { get; set; } = string.Empty;
    public List<ClipRecycleExtraInfo> Extras { get; set; } = new();
    public long TotalBytes { get; set; }
    public long SafeBytes { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ClipRecycleExtrasResult
{
    public bool Ok { get; set; }
    public int Moved { get; set; }
    public long MovedBytes { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public List<string> Files { get; set; } = new();
    public string Message { get; set; } = string.Empty;
}

public sealed class ClipStorageReport
{
    public bool Ok { get; set; } = true;
    public string TempPath { get; set; } = string.Empty;
    public int TempDirs { get; set; }
    public long TempBytes { get; set; }
    public int StaleTempDirs { get; set; }
    public long StaleTempBytes { get; set; }
    public string BackupPath { get; set; } = string.Empty;
    public int BackupCount { get; set; }
    public long BackupBytes { get; set; }
    public string ExportPath { get; set; } = string.Empty;
    public int ExportCount { get; set; }
    public long ExportBytes { get; set; }
    public int StaleExportCount { get; set; }
    public long StaleExportBytes { get; set; }
    public long ReclaimableBytes { get; set; }
    public long SafeReclaimableBytes { get; set; }
    public string GeneratedAtUtc { get; set; } = string.Empty;
}

public sealed class ClipTempCleanupResult
{
    public bool Ok { get; set; } = true;
    public int RemovedCount { get; set; }
    public long RemovedBytes { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class StudioOpenFolderResult
{
    public bool Ok { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Safe disk tools for clips: preview/recycle duplicate copies, report reclaimable space,
/// and remove stale temporary export work folders. User files are never permanently deleted.
/// </summary>
public sealed class ClipDiskCleanupService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".m4v", ".avi"
    };

    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan StaleExportAge = TimeSpan.FromDays(30);

    private readonly ClipLibraryService _clips;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly DataSafetyService? _dataSafety;
    private readonly string _tempRoot;
    private readonly string _exportDir;
    private readonly string _backupDir;
    private readonly Func<string, bool> _recycleFile;

    public ClipDiskCleanupService(
        ClipLibraryService clips,
        DatabaseService db,
        SettingsService settings,
        DataSafetyService? dataSafety = null,
        string? tempRoot = null,
        string? exportDir = null,
        string? backupDir = null,
        Func<string, bool>? recycleFile = null)
    {
        _clips = clips;
        _db = db;
        _settings = settings;
        _dataSafety = dataSafety;
        _tempRoot = string.IsNullOrWhiteSpace(tempRoot)
            ? Path.Combine(Path.GetTempPath(), "NEXUS-ClipStudio")
            : Path.GetFullPath(tempRoot);
        _exportDir = string.IsNullOrWhiteSpace(exportDir) ? ResolveDefaultExportDirectory(db) : Path.GetFullPath(exportDir);
        _backupDir = string.IsNullOrWhiteSpace(backupDir) ? ResolveBackupDirectory() : Path.GetFullPath(backupDir);
        _recycleFile = recycleFile ?? RecycleFileToBin;
    }

    private string ResolveBackupDirectory()
    {
        if (_dataSafety != null && !string.IsNullOrWhiteSpace(_dataSafety.BackupDirectory))
            return _dataSafety.BackupDirectory;
        var configured = (_settings.Current.BackupFolder ?? string.Empty).Trim();
        if (configured.Length > 0) return configured;
        return Path.Combine(_db.DataDirectory, "backups");
    }

    private static string ResolveDefaultExportDirectory(DatabaseService db)
    {
        try
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (!string.IsNullOrWhiteSpace(videos)) return Path.Combine(videos, "NEXUS Exports");
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs)) return Path.Combine(docs, "NEXUS Exports");
        }
        catch { }
        return Path.Combine(db.DataDirectory, "Exports");
    }

    // ---------- Duplicate recycle ----------

    public ClipRecyclePreviewResult RecyclePreview(string contentHash, string keepClipId)
    {
        var result = new ClipRecyclePreviewResult
        {
            ContentHash = contentHash ?? string.Empty,
            KeepClipId = keepClipId ?? string.Empty
        };
        try
        {
            var group = _clips.GetDuplicateGroups()
                .FirstOrDefault(g => string.Equals(g.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase));
            if (group == null)
            {
                result.Message = "That duplicate group was not found. Rescan the clip folders and try again.";
                return result;
            }
            var keep = group.Copies.FirstOrDefault(c => string.Equals(c.Id, keepClipId, StringComparison.OrdinalIgnoreCase))
                ?? group.Copies.FirstOrDefault(c => string.Equals(c.Id, group.PrimaryClipId, StringComparison.OrdinalIgnoreCase))
                ?? group.Copies.FirstOrDefault();
            if (keep == null)
            {
                result.Message = "The copy to keep was not found.";
                return result;
            }
            result.KeepClipId = keep.Id;
            var folders = GetAllowedFolders(group.Copies);
            foreach (var copy in group.Copies)
            {
                if (string.Equals(copy.Id, keep.Id, StringComparison.OrdinalIgnoreCase)) continue;
                var info = new ClipRecycleExtraInfo
                {
                    Id = copy.Id,
                    FileName = copy.FileName,
                    FilePath = copy.FilePath,
                    FolderGroup = copy.FolderGroup,
                    SizeBytes = copy.FileSizeBytes
                };
                try
                {
                    if (File.Exists(copy.FilePath))
                    {
                        var fi = new FileInfo(copy.FilePath);
                        info.SizeBytes = fi.Length;
                        result.TotalBytes += fi.Length;
                    }
                }
                catch { }

                if (string.Equals(Path.GetFullPath(copy.FilePath), Path.GetFullPath(keep.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    info.SafeToRecycle = false;
                    info.Reason = "This path is the copy to keep.";
                }
                else if (!File.Exists(copy.FilePath))
                {
                    info.SafeToRecycle = false;
                    info.Reason = "File not found on disk.";
                }
                else if (!IsVideoFile(copy.FilePath))
                {
                    info.SafeToRecycle = false;
                    info.Reason = "Not a video file.";
                }
                else if (!IsPathInsideFolders(copy.FilePath, folders))
                {
                    info.SafeToRecycle = false;
                    info.Reason = "Outside the configured clip folders.";
                }
                else
                {
                    info.SafeToRecycle = true;
                    result.SafeBytes += info.SizeBytes;
                }
                result.Extras.Add(info);
            }
            result.Ok = true;
            result.Message = result.Extras.Count == 0
                ? "There are no extra copies in this group."
                : $"{result.Extras.Count(c => c.SafeToRecycle)} extra cop{(result.Extras.Count(c => c.SafeToRecycle) == 1 ? "y" : "ies")} can move to the Recycle Bin.";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "Could not build the recycle preview: " + ex.Message;
            return result;
        }
    }

    public ClipRecycleExtrasResult RecycleExtras(string contentHash, string keepClipId)
    {
        var preview = RecyclePreview(contentHash, keepClipId);
        var result = new ClipRecycleExtrasResult();
        if (!preview.Ok)
        {
            result.Failed = 1;
            result.Message = preview.Message;
            return result;
        }
        if (preview.Extras.Count == 0)
        {
            result.Failed = 1;
            result.Message = "There are no extra copies to recycle.";
            return result;
        }

        foreach (var extra in preview.Extras)
        {
            if (!extra.SafeToRecycle)
            {
                result.Skipped++;
                result.Failed++;
                continue;
            }
            var size = extra.SizeBytes;
            bool recycled;
            try
            {
                recycled = _recycleFile(extra.FilePath);
            }
            catch
            {
                recycled = false;
            }
            if (!recycled || File.Exists(extra.FilePath))
            {
                result.Failed++;
                continue;
            }

            try { _clips.RemoveClipFromIndex(extra.Id); } catch { }
            try { _db.RemoveClipExclusion(extra.FilePath); } catch { }
            result.Moved++;
            result.MovedBytes += size;
            result.Files.Add(extra.FileName);
        }

        result.Ok = result.Moved > 0 && result.Failed == 0;
        if (result.Moved > 0 && result.Failed == 0)
            result.Message = $"{result.Moved} extra cop{(result.Moved == 1 ? "y" : "ies")} moved to the Windows Recycle Bin.";
        else if (result.Moved > 0)
            result.Message = $"{result.Moved} cop{(result.Moved == 1 ? "y" : "ies")} moved to the Recycle Bin. {result.Failed} could not be moved and stayed in the library.";
        else
            result.Message = "No files were moved to the Recycle Bin. Copy a path from the preview to remove the file yourself.";
        return result;
    }

    private List<string> GetAllowedFolders(IEnumerable<ClipRecord> copies)
    {
        var configured = (_settings.Current.ClipFolders ?? new List<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (configured.Count > 0) return configured;
        return copies
            .Select(c => c.SourceRoot)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsVideoFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrWhiteSpace(ext) && VideoExtensions.Contains(ext);
    }

    /// <summary>Returns true only when the file is inside one of the configured folders (not a sibling prefix or traversal).</summary>
    public static bool IsPathInsideFolders(string? filePath, IEnumerable<string>? folders)
    {
        if (string.IsNullOrWhiteSpace(filePath) || folders == null) return false;
        string fullFile;
        try { fullFile = Path.GetFullPath(filePath); }
        catch { return false; }
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            string fullFolder;
            try { fullFolder = Path.GetFullPath(folder); }
            catch { continue; }
            fullFolder = fullFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var prefix = fullFolder + Path.DirectorySeparatorChar;
            if (fullFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ---------- Storage report and cleanup ----------

    public ClipStorageReport StorageReport()
    {
        var report = new ClipStorageReport
        {
            TempPath = _tempRoot,
            BackupPath = _backupDir,
            ExportPath = _exportDir,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O")
        };
        try
        {
            var now = DateTime.UtcNow;
            if (Directory.Exists(_tempRoot))
            {
                foreach (var entry in SafeEnumerate(_tempRoot))
                {
                    bool isDir;
                    DateTime lastWrite;
                    long bytes;
                    try
                    {
                        isDir = Directory.Exists(entry);
                        if (isDir)
                        {
                            lastWrite = Directory.GetLastWriteTimeUtc(entry);
                            bytes = MeasureDirectory(entry).Bytes;
                        }
                        else
                        {
                            var fi = new FileInfo(entry);
                            lastWrite = fi.LastWriteTimeUtc;
                            bytes = fi.Length;
                        }
                    }
                    catch { continue; }
                    if (isDir) report.TempDirs++;
                    report.TempBytes += bytes;
                    if (now - lastWrite > StaleTempAge)
                    {
                        if (isDir) report.StaleTempDirs++;
                        report.StaleTempBytes += bytes;
                    }
                }
            }

            foreach (var file in SafeEnumerateFiles(_backupDir, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    report.BackupCount++;
                    report.BackupBytes += new FileInfo(file).Length;
                }
                catch { }
            }

            if (Directory.Exists(_exportDir))
            {
                foreach (var file in SafeEnumerateFiles(_exportDir, SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        if (!IsVideoFile(file)) continue;
                        var fi = new FileInfo(file);
                        report.ExportCount++;
                        report.ExportBytes += fi.Length;
                        if (now - fi.LastWriteTimeUtc > StaleExportAge)
                        {
                            report.StaleExportCount++;
                            report.StaleExportBytes += fi.Length;
                        }
                    }
                    catch { }
                }
            }

            report.SafeReclaimableBytes = report.StaleTempBytes;
            report.ReclaimableBytes = report.StaleTempBytes + report.StaleExportBytes;
        }
        catch
        {
            report.Ok = false;
        }
        return report;
    }

    public ClipTempCleanupResult CleanTempExports()
    {
        var result = new ClipTempCleanupResult();
        try
        {
            if (!Directory.Exists(_tempRoot))
            {
                result.Message = "There are no temporary export files to clean.";
                return result;
            }
            var now = DateTime.UtcNow;
            foreach (var entry in SafeEnumerate(_tempRoot))
            {
                try
                {
                    var isDir = Directory.Exists(entry);
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    long bytes;
                    DateTime lastWrite;
                    if (isDir)
                    {
                        lastWrite = Directory.GetLastWriteTimeUtc(entry);
                        bytes = MeasureDirectory(entry).Bytes;
                    }
                    else
                    {
                        var fi = new FileInfo(entry);
                        lastWrite = fi.LastWriteTimeUtc;
                        bytes = fi.Length;
                    }
                    if (now - lastWrite <= StaleTempAge) continue;
                    if (isDir) Directory.Delete(entry, recursive: true);
                    else File.Delete(entry);
                    result.RemovedCount++;
                    result.RemovedBytes += bytes;
                }
                catch { }
            }
            result.Message = result.RemovedCount > 0
                ? $"Removed {result.RemovedCount} old temporary export item{(result.RemovedCount == 1 ? "" : "s")}."
                : "No old temporary export files needed cleaning.";
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = "Could not clean temporary export files: " + ex.Message;
        }
        return result;
    }

    public StudioOpenFolderResult OpenFolder(string? target)
    {
        var result = new StudioOpenFolderResult();
        try
        {
            var key = (target ?? string.Empty).Trim().ToLowerInvariant();
            var path = key switch
            {
                "backup" or "backups" => _backupDir,
                "exports" or "export" => _exportDir,
                "temp" or "temporary" => _tempRoot,
                _ => string.Empty
            };
            if (path.Length == 0)
            {
                result.Message = "Unknown folder target.";
                return result;
            }
            Directory.CreateDirectory(path);
            result.Path = path;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            result.Ok = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Message = ex.Message;
            return result;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir, SearchOption option)
    {
        try
        {
            if (!Directory.Exists(dir)) return Array.Empty<string>();
            return Directory.EnumerateFiles(dir, "*", option).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    private static (long Bytes, int Files) MeasureDirectory(string dir)
    {
        long bytes = 0;
        int files = 0;
        try
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(current); }
                catch { continue; }
                foreach (var entry in entries)
                {
                    try
                    {
                        var attrs = File.GetAttributes(entry);
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attrs & FileAttributes.Directory) != 0)
                        {
                            stack.Push(entry);
                        }
                        else
                        {
                            files++;
                            bytes += new FileInfo(entry).Length;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return (bytes, files);
    }

    // ---------- Windows Recycle Bin ----------

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    private static bool RecycleFileToBin(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path)) return false;
        var result = 1;
        var thread = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = path + "\0",
                    fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI),
                    fAnyOperationsAborted = false
                };
                result = SHFileOperationW(ref op);
                if (op.fAnyOperationsAborted) result = 1;
            }
            catch
            {
                result = 1;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) return false;
        return result == 0;
    }
}
