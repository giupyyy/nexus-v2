using System.IO;
using System.Text;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipToolsV2Tests : IDisposable
{
    private readonly string _dir;

    public ClipToolsV2Tests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clip-tools-v2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Watcher_Helper_Filters_Clip_Extensions_And_Temporary_Files()
    {
        Assert.True(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\Fortnite\win.mp4"));
        Assert.True(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\win.MKV"));
        Assert.True(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\clip.mov"));
        Assert.True(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\clip.webm"));

        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\clip.mp4.tmp"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\clip.part"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\clip.crdownload"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\notes.txt"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\~clip.mp4"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(@"C:\clips\.hidden.mp4"));
        Assert.False(ClipFolderWatcherService.IsCandidateClipFile(""));

        Assert.True(ClipFolderWatcherService.ShouldIgnorePath(@"C:\clips\recording.mkv.part"));
        Assert.False(ClipFolderWatcherService.ShouldIgnorePath(@"C:\clips\recording.mkv"));
    }

    [Fact]
    public void Watcher_Configure_Reports_Status_And_Can_Be_Disabled_And_Disposed()
    {
        using var watcher = new ClipFolderWatcherService();

        watcher.Configure(new[] { _dir }, enabled: false, () => { });
        var off = watcher.Status;
        Assert.False(off.Enabled);
        Assert.False(off.Watching);
        Assert.Empty(off.Folders);

        watcher.Configure(new[] { _dir, Path.Combine(_dir, "missing") }, enabled: true, () => { });
        var on = watcher.Status;
        Assert.True(on.Enabled);
        Assert.True(on.Watching);
        Assert.Single(on.Folders);
        Assert.Equal(Path.GetFullPath(_dir), on.Folders[0]);

        watcher.Configure(Array.Empty<string>(), enabled: true, () => { });
        Assert.False(watcher.Status.Watching);
        Assert.True(watcher.Status.Enabled);
    }

    [Fact]
    public async Task Watcher_Fires_Once_After_New_Clip_Stabilizes()
    {
        using var watcher = new ClipFolderWatcherService();
        var fired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        watcher.Configure(new[] { _dir }, enabled: true, () =>
        {
            Interlocked.Increment(ref count);
            fired.TrySetResult(true);
        });

        var clipPath = Path.Combine(_dir, "new-clip.mp4");
        File.WriteAllBytes(clipPath, Encoding.UTF8.GetBytes("first-write"));
        await Task.Delay(120);
        File.WriteAllBytes(clipPath, Encoding.UTF8.GetBytes("finished-clip-bytes"));

        var completed = await Task.WhenAny(fired.Task, Task.Delay(6000));
        Assert.Same(fired.Task, completed);
        Assert.True(await fired.Task);

        // Further writes inside the debounce window must not cause a burst of callbacks.
        await Task.Delay(700);
        Assert.Equal(1, Volatile.Read(ref count));

        // Temporary files do not trigger a callback.
        File.WriteAllText(Path.Combine(_dir, "unfinished.mp4.part"), "partial");
        await Task.Delay(2200);
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public void Path_Safety_Rejects_Outside_Folders_And_Sibling_Prefixes()
    {
        var root = Path.Combine(_dir, "clips");
        var nested = Path.Combine(root, "Fortnite", "clip.mp4");
        var sibling = Path.Combine(_dir, "clips-other", "clip.mp4");
        var siblingPrefix = Path.Combine(_dir, "clips2", "clip.mp4");

        Assert.True(ClipDiskCleanupService.IsPathInsideFolders(nested, new[] { root }));
        Assert.False(ClipDiskCleanupService.IsPathInsideFolders(sibling, new[] { root }));
        Assert.False(ClipDiskCleanupService.IsPathInsideFolders(siblingPrefix, new[] { root }));
        Assert.False(ClipDiskCleanupService.IsPathInsideFolders(root, new[] { root }));
        Assert.False(ClipDiskCleanupService.IsPathInsideFolders(null, new[] { root }));
        Assert.False(ClipDiskCleanupService.IsPathInsideFolders(nested, Array.Empty<string>()));

        Assert.True(ClipDiskCleanupService.IsVideoFile("clip.mp4"));
        Assert.True(ClipDiskCleanupService.IsVideoFile("clip.MKV"));
        Assert.False(ClipDiskCleanupService.IsVideoFile("clip.txt"));
        Assert.False(ClipDiskCleanupService.IsVideoFile("clip.mp4.part"));
    }

    [Fact]
    public void RecyclePreview_And_RecycleExtras_Move_Only_Safe_Extra_Copies_To_Recycle()
    {
        var dataDir = Path.Combine(_dir, "data");
        var clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(Path.Combine(clipsDir, "Fortnite"));
        Directory.CreateDirectory(Path.Combine(clipsDir, "Roblox"));
        var db = new DatabaseService(dataDir);
        var settings = new SettingsService(db);
        settings.Current.ClipFolders = new List<string> { clipsDir };
        settings.Save(settings.Current);
        var clips = new ClipLibraryService(db, settings);

        var bytes = "same-duplicate-video-content";
        var pathA = Path.Combine(clipsDir, "Fortnite", "dup-a.mp4");
        var pathB = Path.Combine(clipsDir, "Roblox", "dup-b.mp4");
        File.WriteAllBytes(pathA, Encoding.UTF8.GetBytes(bytes));
        File.WriteAllBytes(pathB, Encoding.UTF8.GetBytes(bytes));
        clips.ScanAndRefresh(autoLink: false);

        var group = clips.GetDuplicateGroups().Single();
        var primary = group.Copies.Single(c => c.Id == group.PrimaryClipId);
        var other = group.Copies.Single(c => c.Id != group.PrimaryClipId);

        var recycledPaths = new List<string>();
        var service = new ClipDiskCleanupService(
            clips,
            db,
            settings,
            dataSafety: null,
            tempRoot: Path.Combine(_dir, "temp"),
            exportDir: Path.Combine(_dir, "exports"),
            backupDir: Path.Combine(_dir, "backups"),
            recycleFile: path =>
            {
                if (!File.Exists(path)) return false;
                File.Delete(path);
                recycledPaths.Add(path);
                return true;
            });

        var preview = service.RecyclePreview(group.ContentHash, primary.Id);
        Assert.True(preview.Ok);
        Assert.Equal(primary.Id, preview.KeepClipId);
        var extra = Assert.Single(preview.Extras);
        Assert.Equal(other.Id, extra.Id);
        Assert.True(extra.SafeToRecycle);
        Assert.Equal(new FileInfo(pathB).Length, preview.SafeBytes);

        var result = service.RecycleExtras(group.ContentHash, primary.Id);
        Assert.True(result.Ok);
        Assert.Equal(1, result.Moved);
        Assert.Equal(0, result.Failed);
        Assert.Equal(preview.SafeBytes, result.MovedBytes);
        Assert.Equal(other.FilePath, Assert.Single(recycledPaths));
        Assert.True(File.Exists(pathA));
        Assert.True(File.Exists(primary.FilePath));
        Assert.False(File.Exists(other.FilePath));

        // The recycled copy is removed from the index and does not stay in the hidden list.
        Assert.DoesNotContain(db.GetClips(), c => c.Id == other.Id);
        Assert.Empty(clips.GetHiddenClips());
        Assert.DoesNotContain(other.FilePath, db.GetClipExclusions());
    }

    [Fact]
    public void RecycleExtras_Refuses_Copies_Outside_Configured_Clip_Folders()
    {
        var dataDir = Path.Combine(_dir, "data");
        var clipsDir = Path.Combine(_dir, "clips");
        var otherDir = Path.Combine(_dir, "other");
        Directory.CreateDirectory(Path.Combine(clipsDir, "Fortnite"));
        Directory.CreateDirectory(otherDir);
        var db = new DatabaseService(dataDir);
        var settings = new SettingsService(db);
        settings.Current.ClipFolders = new List<string> { clipsDir };
        settings.Save(settings.Current);
        var clips = new ClipLibraryService(db, settings);

        var bytes = "same-duplicate-video-content";
        var pathA = Path.Combine(clipsDir, "Fortnite", "dup-a.mp4");
        var pathB = Path.Combine(clipsDir, "Fortnite", "dup-b.mp4");
        File.WriteAllBytes(pathA, Encoding.UTF8.GetBytes(bytes));
        File.WriteAllBytes(pathB, Encoding.UTF8.GetBytes(bytes));
        clips.ScanAndRefresh(autoLink: false);
        var group = clips.GetDuplicateGroups().Single();

        // Point the configured clip folder somewhere else. SourceRoot must not override it.
        settings.Current.ClipFolders = new List<string> { otherDir };
        settings.Save(settings.Current);

        var service = new ClipDiskCleanupService(
            clips,
            db,
            settings,
            dataSafety: null,
            tempRoot: Path.Combine(_dir, "temp"),
            exportDir: Path.Combine(_dir, "exports"),
            backupDir: Path.Combine(_dir, "backups"),
            recycleFile: _ => throw new InvalidOperationException("Unsafe path must not be recycled."));

        var preview = service.RecyclePreview(group.ContentHash, group.PrimaryClipId);
        Assert.True(preview.Ok);
        var extra = Assert.Single(preview.Extras);
        Assert.False(extra.SafeToRecycle);
        Assert.Contains("Outside", extra.Reason);

        var result = service.RecycleExtras(group.ContentHash, group.PrimaryClipId);
        Assert.False(result.Ok);
        Assert.Equal(0, result.Moved);
        Assert.True(result.Failed >= 1);
        Assert.True(File.Exists(pathA));
        Assert.True(File.Exists(pathB));
    }

    [Fact]
    public void StorageReport_Counts_Files_And_CleanTemp_Removes_Only_Stale_Temp_Items()
    {
        var dataDir = Path.Combine(_dir, "data");
        var db = new DatabaseService(dataDir);
        var settings = new SettingsService(db);
        var clips = new ClipLibraryService(db, settings);

        var tempRoot = Path.Combine(_dir, "storage", "temp");
        var exportDir = Path.Combine(_dir, "storage", "exports");
        var backupDir = Path.Combine(_dir, "storage", "backups");
        var oldJob = Path.Combine(tempRoot, "old-job");
        var newJob = Path.Combine(tempRoot, "new-job");
        Directory.CreateDirectory(oldJob);
        Directory.CreateDirectory(newJob);
        Directory.CreateDirectory(exportDir);
        Directory.CreateDirectory(backupDir);

        File.WriteAllBytes(Path.Combine(oldJob, "work.tmp"), new byte[100]);
        File.WriteAllBytes(Path.Combine(newJob, "work.tmp"), new byte[30]);
        Directory.SetLastWriteTimeUtc(oldJob, DateTime.UtcNow.AddHours(-3));
        Directory.SetLastWriteTimeUtc(newJob, DateTime.UtcNow.AddMinutes(-5));

        var oldExport = Path.Combine(exportDir, "old-export.mp4");
        var newExport = Path.Combine(exportDir, "new-export.mp4");
        File.WriteAllBytes(oldExport, new byte[200]);
        File.WriteAllBytes(newExport, new byte[80]);
        File.SetLastWriteTimeUtc(oldExport, DateTime.UtcNow.AddDays(-40));
        File.WriteAllText(Path.Combine(exportDir, "notes.txt"), "not a video");

        File.WriteAllBytes(Path.Combine(backupDir, "nexus-auto-1.db"), new byte[50]);
        File.WriteAllBytes(Path.Combine(backupDir, "nexus-auto-2.db"), new byte[70]);

        var service = new ClipDiskCleanupService(
            clips, db, settings, dataSafety: null,
            tempRoot: tempRoot, exportDir: exportDir, backupDir: backupDir,
            recycleFile: _ => false);

        var report = service.StorageReport();
        Assert.True(report.Ok);
        Assert.Equal(2, report.TempDirs);
        Assert.Equal(130, report.TempBytes);
        Assert.Equal(1, report.StaleTempDirs);
        Assert.Equal(100, report.StaleTempBytes);
        Assert.Equal(2, report.BackupCount);
        Assert.Equal(120, report.BackupBytes);
        Assert.Equal(2, report.ExportCount);
        Assert.Equal(280, report.ExportBytes);
        Assert.Equal(1, report.StaleExportCount);
        Assert.Equal(200, report.StaleExportBytes);
        Assert.Equal(100, report.SafeReclaimableBytes);
        Assert.Equal(300, report.ReclaimableBytes);

        var clean = service.CleanTempExports();
        Assert.True(clean.Ok);
        Assert.Equal(1, clean.RemovedCount);
        Assert.Equal(100, clean.RemovedBytes);
        Assert.False(Directory.Exists(oldJob));
        Assert.True(Directory.Exists(newJob));
        Assert.True(File.Exists(oldExport));
        Assert.True(File.Exists(newExport));
        Assert.True(File.Exists(Path.Combine(backupDir, "nexus-auto-1.db")));

        var after = service.StorageReport();
        Assert.Equal(1, after.TempDirs);
        Assert.Equal(30, after.TempBytes);
        Assert.Equal(0, after.StaleTempDirs);
        Assert.Equal(0, after.SafeReclaimableBytes);
        Assert.Equal(200, after.ReclaimableBytes);
    }
}
