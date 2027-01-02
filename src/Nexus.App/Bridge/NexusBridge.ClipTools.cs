using System.IO;
using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    // Routes handled here (wired in NexusBridge.cs):
    // clips:watchStatus, clips:watchRestart, clips:recyclePreview, clips:recycleExtraCopies,
    // studio:storageReport, studio:cleanTemp, studio:openFolder

    private readonly object _clipToolsSync = new();
    private ClipFolderWatcherService? _clipFolderWatcher;
    private ClipDiskCleanupService? _clipDiskCleanup;
    private DateTime? _lastClipWatchChangeUtc;
    private int _clipWatchRetryScheduled;
    private int _clipWatchRetries;

    private void EnsureClipTools()
    {
        if (_clipFolderWatcher != null && _clipDiskCleanup != null) return;
        lock (_clipToolsSync)
        {
            _clipFolderWatcher ??= new ClipFolderWatcherService();
            _clipDiskCleanup ??= new ClipDiskCleanupService(_clips, _db, _settings, _dataSafety);
        }
    }

    /// <summary>Starts or stops the clip folder watchers from the current settings. Safe to call repeatedly.</summary>
    public void RestartClipFolderWatcher()
    {
        try
        {
            EnsureClipTools();
            var settings = _settings.Current;
            var enabled = settings.ClipFolderWatchEnabled && _settings.HasValidClipFolders();
            var folders = (settings.ClipFolders ?? new List<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            ClipFolderWatcherService watcher;
            lock (_clipToolsSync) watcher = _clipFolderWatcher!;
            watcher.Configure(folders, enabled, OnClipFolderChanged);
        }
        catch { }
    }

    public void DisposeClipFolderWatcher()
    {
        try
        {
            lock (_clipToolsSync)
            {
                _clipFolderWatcher?.Dispose();
                _clipFolderWatcher = null;
            }
        }
        catch { }
    }

    private void OnClipFolderChanged()
    {
        try
        {
            var now = DateTime.UtcNow;
            _lastClipWatchChangeUtc = now;
            if (!ClipsEnabled()) return;
            if (_clips.GetScanProgress().Running)
            {
                ScheduleClipWatchRetry();
                return;
            }
            Interlocked.Exchange(ref _clipWatchRetries, 0);
            _clips.StartScanInBackground(_settings.Current.ClipAutoLink);
            Emit("clips:changed", new { reason = "folder-watch", atUtc = now.ToString("O"), scanning = true });
            _ = Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < 240; i++)
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                        if (_clips.GetScanProgress().Running) continue;
                        try
                        {
                            Emit("clips:changed", new
                            {
                                reason = "folder-watch",
                                atUtc = DateTime.UtcNow.ToString("O"),
                                scanning = false
                            });
                        }
                        catch { }
                        return;
                    }
                }
                catch { }
            });
        }
        catch { }
    }

    private void ScheduleClipWatchRetry()
    {
        if (Interlocked.CompareExchange(ref _clipWatchRetryScheduled, 1, 0) != 0) return;
        if (Interlocked.Increment(ref _clipWatchRetries) > 10)
        {
            Interlocked.Exchange(ref _clipWatchRetryScheduled, 0);
            Interlocked.Exchange(ref _clipWatchRetries, 0);
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(2000).ConfigureAwait(false); }
            catch { }
            Interlocked.Exchange(ref _clipWatchRetryScheduled, 0);
            try
            {
                if (!ClipsEnabled()) return;
                if (_clips.GetScanProgress().Running)
                {
                    ScheduleClipWatchRetry();
                    return;
                }
                OnClipFolderChanged();
            }
            catch { }
        });
    }

    private object ClipWatchStatusAction()
    {
        try
        {
            EnsureClipTools();
            ClipFolderWatcherService watcher;
            lock (_clipToolsSync) watcher = _clipFolderWatcher!;
            var status = watcher.Status;
            var progress = _clips.GetScanProgress();
            var lastChange = status.LastChangeUtc ?? _lastClipWatchChangeUtc?.ToString("O");
            return new
            {
                enabled = status.Enabled,
                watching = status.Watching,
                folders = status.Folders,
                lastChangeUtc = lastChange,
                lastError = status.LastError,
                scanning = progress.Running,
                scanProgress = progress
            };
        }
        catch (Exception ex)
        {
            return new
            {
                enabled = false,
                watching = false,
                folders = new List<string>(),
                lastChangeUtc = (string?)null,
                lastError = ex.Message,
                scanning = false,
                scanProgress = (ClipScanProgress?)null
            };
        }
    }

    private object ClipWatchRestartAction()
    {
        RestartClipFolderWatcher();
        return ClipWatchStatusAction();
    }

    // ---------- Duplicate Recycle Bin cleanup ----------

    private ClipDiskCleanupService ClipCleanupService
    {
        get
        {
            EnsureClipTools();
            lock (_clipToolsSync) return _clipDiskCleanup!;
        }
    }

    private object ClipRecyclePreviewAction(JsonObject? p)
    {
        var contentHash = GetStringOrNull(p, "contentHash") ?? GetStringOrNull(p, "hash") ?? string.Empty;
        var keepId = GetStringOrNull(p, "keepId") ?? GetStringOrNull(p, "keepClipId") ?? string.Empty;
        return ClipCleanupService.RecyclePreview(contentHash, keepId);
    }

    private object ClipRecycleExtrasAction(JsonObject? p)
    {
        var contentHash = GetStringOrNull(p, "contentHash") ?? GetStringOrNull(p, "hash") ?? string.Empty;
        var keepId = GetStringOrNull(p, "keepId") ?? GetStringOrNull(p, "keepClipId") ?? string.Empty;
        return ClipCleanupService.RecycleExtras(contentHash, keepId);
    }

    // ---------- Storage report and temp cleanup ----------

    private object StudioStorageReportAction() => ClipCleanupService.StorageReport();

    private object StudioCleanTempAction() => ClipCleanupService.CleanTempExports();

    private object StudioOpenFolderAction(JsonObject? p)
    {
        var target = GetStringOrNull(p, "target") ?? GetStringOrNull(p, "which") ?? string.Empty;
        return ClipCleanupService.OpenFolder(target);
    }
}
