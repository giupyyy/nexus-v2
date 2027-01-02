using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    // Routes handled here:
    // clips:folderCovers, clips:setFolderCover, clips:duplicates, clips:removeFromIndex,
    // clips:restoreHidden, clips:studioStatus, clips:exportMontage, clips:exportTrim, clips:exportRecap,
    // clips:exportQueue, clips:queueExport, clips:cancelExport, clips:retryExport, clips:removeExportJob

    private readonly object _clipQueueSync = new();
    private ClipExportQueueService? _clipExportQueue;

    private object ClipFolderCoversAction() => new { covers = _clips.GetFolderCovers() };

    private object SetClipFolderCoverAction(JsonObject? p)
    {
        var folder = GetStringOrNull(p, "folder") ?? string.Empty;
        var clipId = GetStringOrNull(p, "clipId");
        _clips.SetFolderCover(folder, clipId);
        return new { ok = true, covers = _clips.GetFolderCovers() };
    }

    private object ClipDuplicatesAction()
    {
        var groups = _clips.GetDuplicateGroups();
        var hidden = _clips.GetHiddenClips();
        return new { groups, hidden, hiddenCount = hidden.Count };
    }

    private object ClipRemoveFromIndexAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        var ok = _clips.RemoveClipFromIndex(id);
        return new
        {
            ok,
            hiddenCount = _clips.GetHiddenClips().Count,
            message = ok
                ? "Clip removed from the NEXUS index. The video file stays on disk."
                : "Clip was not found in the index."
        };
    }

    private object ClipRestoreHiddenAction()
    {
        var restored = _clips.RestoreHiddenClips();
        if (restored > 0 && ClipsEnabled())
        {
            try { _clips.ScanAndRefresh(_settings.Current.ClipAutoLink); } catch { }
        }
        return new
        {
            ok = true,
            restored,
            hiddenCount = _clips.GetHiddenClips().Count,
            message = restored > 0
                ? $"{restored} hidden clip(s) restored to the NEXUS index."
                : "No hidden clips to restore."
        };
    }

    // ---------- Export queue ----------

    /// <summary>Starts the export queue event pump. Safe to call more than once.</summary>
    public void InitClipExportQueue()
    {
        lock (_clipQueueSync)
        {
            if (_clipExportQueue != null) return;
            var queue = new ClipExportQueueService();
            queue.Changed = OnClipExportJobChanged;
            _clipExportQueue = queue;
        }
        try { _ = Task.Run(TryCleanupStaleStudioTemp); } catch { }
    }

    private ClipExportQueueService ClipQueue
    {
        get
        {
            InitClipExportQueue();
            return _clipExportQueue!;
        }
    }

    private void OnClipExportJobChanged(ClipExportJob job)
    {
        try
        {
            Emit("clips:exportProgress", job);
            if (job.Status is "done" or "failed" or "cancelled")
                Emit("clips:exportDone", job);
            if (job.Status is "done" or "failed")
                NotifyClipExportFinished(job);
        }
        catch { }
    }

    private void NotifyClipExportFinished(ClipExportJob job)
    {
        try
        {
            if (_window is not MainWindow window) return;
            var title = job.Status == "done" ? "Export finished" : "Export failed";
            var text = job.Status == "done" ? $"{job.Title} is ready." : $"{job.Title} could not be built.";
            _ = window.Dispatcher.BeginInvoke(new Action(() => window.ShowTrayNotice(title, text)));
        }
        catch { }
    }

    private static void TryCleanupStaleStudioTemp()
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "NEXUS-ClipStudio");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromHours(24))
                        Directory.Delete(dir, recursive: true);
                }
                catch { }
            }
        }
        catch { }
    }

    private string GetDefaultExportDirectory()
    {
        try
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (!string.IsNullOrWhiteSpace(videos)) return Path.Combine(videos, "NEXUS Exports");
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(docs)) return Path.Combine(docs, "NEXUS Exports");
        }
        catch { }
        return Path.Combine(_db.DataDirectory, "Exports");
    }

    private string EnsureDefaultExportDir()
    {
        var dir = GetDefaultExportDirectory();
        try { Directory.CreateDirectory(dir); } catch { }
        return dir;
    }

    private static string MakeUniqueFilePath(string dir, string fileName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string((fileName ?? string.Empty).Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safe)) safe = "NEXUS-Export.mp4";
        if (!Path.HasExtension(safe)) safe += ".mp4";
        var path = Path.Combine(dir, safe);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem}-{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}-{DateTime.Now:HHmmssfff}{ext}");
    }

    private static string MakeSafePart(string? value, int maxLength = 36)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = value.Trim()
            .Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == ' ' ? ch : ' ')
            .ToArray();
        var parts = new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var joined = string.Join("-", parts).Trim('-');
        if (joined.Length > maxLength) joined = joined[..maxLength].Trim('-');
        return joined;
    }

    private static bool ReadHideFileName(JsonObject? p)
    {
        if (GetBool(p, "hideFileName") ?? false) return true;
        if (p?["privacy"] is JsonObject privacy && (GetBool(privacy, "hideFileName") ?? false)) return true;
        return false;
    }

    private static string BuildExportFileName(string type, string title, JsonObject? p)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        if (ReadHideFileName(p)) return $"NEXUS-Export-{stamp}.mp4";
        var safeTitle = MakeSafePart(title);
        var prefix = type switch
        {
            "trim" => "NEXUS-Trim",
            "recap" or "smartRecap" => "NEXUS-Recap",
            _ => "NEXUS-Montage"
        };
        return string.IsNullOrWhiteSpace(safeTitle) ? $"{prefix}-{stamp}.mp4" : $"{prefix}-{safeTitle}-{stamp}.mp4";
    }

    private static StudioVideoOptions ReadStudioOptions(JsonObject? p, string title)
    {
        var aspect = (GetStringOrNull(p, "aspect") ?? "landscape").Trim().ToLowerInvariant();
        var resolution = (GetStringOrNull(p, "resolution") ?? "720p").Trim().ToLowerInvariant();
        var target = GetDouble(p, "targetSizeMb");
        if (target.HasValue && (!double.IsFinite(target.Value) || target.Value <= 0)) target = null;
        var hide = GetBool(p, "hideMetadata") ?? false;
        var burn = GetBool(p, "burnTitle") ?? false;
        if (p?["privacy"] is JsonObject privacy && (GetBool(privacy, "hideMetadata") ?? false))
            hide = true;
        return new StudioVideoOptions
        {
            Aspect = aspect,
            Resolution = resolution,
            TargetSizeMb = target,
            HideMetadata = hide,
            BurnTitle = burn,
            Title = title
        };
    }

    private static bool HasStudioOptionKeys(JsonObject? p)
    {
        if (p == null) return false;
        return p.ContainsKey("aspect") || p.ContainsKey("resolution") || p.ContainsKey("targetSizeMb")
            || p.ContainsKey("hideMetadata") || p.ContainsKey("burnTitle") || p.ContainsKey("privacy");
    }

    private static List<string> ReadStudioStrings(JsonObject? p, string key)
    {
        var list = new List<string>();
        if (p?[key] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                try
                {
                    var value = node?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(value)) list.Add(value!);
                }
                catch { }
            }
        }
        return list;
    }

    private object ClipStudioStatusAction()
    {
        var queue = ClipQueue;
        var jobs = queue.List();
        return new
        {
            ok = true,
            ffmpegAvailable = ClipStudioService.IsFfmpegAvailable(),
            exportDir = EnsureDefaultExportDir(),
            queueCount = jobs.Count,
            activeCount = queue.ActiveCount
        };
    }

    private object ClipExportQueueAction()
    {
        var queue = ClipQueue;
        return new
        {
            jobs = queue.List(),
            exportDir = EnsureDefaultExportDir(),
            ffmpegAvailable = ClipStudioService.IsFfmpegAvailable()
        };
    }

    private object ClipQueueExportAction(JsonObject? p)
    {
        var rawType = (GetStringOrNull(p, "type") ?? "montage").Trim();
        var normalized = rawType.ToLowerInvariant();
        var type = normalized switch
        {
            "montage" => "montage",
            "trim" => "trim",
            "socialtrim" => "trim",
            "recap" => "recap",
            "smartrecap" => "smartRecap",
            _ => rawType
        };
        if (type is not ("montage" or "trim" or "recap" or "smartRecap"))
            return new { ok = false, message = $"Unknown export type: {rawType}" };

        var title = GetStringOrNull(p, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = type switch
            {
                "trim" => "Trimmed clip",
                "recap" or "smartRecap" => "NEXUS Recap",
                _ => "NEXUS Montage"
            };
        }

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var dir = EnsureDefaultExportDir();
            outputPath = MakeUniqueFilePath(dir, BuildExportFileName(type, title!, p));
        }
        else
        {
            outputPath = outputPath!.Trim();
            EnsureOutputDirectory(outputPath);
        }

        var paramsClone = p?.DeepClone().AsObject();
        var jobType = type;
        var jobTitle = title!;
        var jobOutput = outputPath!;
        Task<StudioExportResult> Runner(CancellationToken ct, Action<int, string> progress) =>
            RunClipExportJobAsync(jobType, paramsClone, jobOutput, progress, ct);

        var job = ClipQueue.Enqueue(jobType, jobTitle, jobOutput, Runner);
        return new { ok = true, job };
    }

    private object ClipCancelExportAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        var ok = ClipQueue.Cancel(id, out var message);
        return new { ok, job = ClipQueue.Find(id), message };
    }

    private object ClipRetryExportAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        var job = ClipQueue.Retry(id, out var message);
        return new { ok = job != null, job, message };
    }

    private object ClipRemoveExportJobAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        var ok = ClipQueue.Remove(id, out var message);
        return new { ok, message };
    }

    private async Task<StudioExportResult> RunClipExportJobAsync(
        string type, JsonObject? p, string outputPath, Action<int, string> progress, CancellationToken ct)
    {
        try
        {
            if (!ClipStudioService.IsFfmpegAvailable())
                return new StudioExportResult
                {
                    Ok = false,
                    Message = "ffmpeg is needed for video exports. Install ffmpeg and add it to PATH, or set NEXUS_FFMPEG to ffmpeg.exe."
                };

            if (type == "trim")
            {
                var clipId = GetStringOrNull(p, "clipId") ?? GetStringOrNull(p, "id");
                var clip = string.IsNullOrWhiteSpace(clipId) ? null : _clips.GetClipById(clipId!);
                if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
                    return new StudioExportResult { Ok = false, Message = "Clip was not found on disk. Rescan the clip folders and try again." };
                var start = GetDouble(p, "startSeconds") ?? 0;
                var end = GetDouble(p, "endSeconds");
                var title = GetStringOrNull(p, "title") ?? Path.GetFileNameWithoutExtension(clip.FileName);
                if (string.IsNullOrWhiteSpace(title)) title = "NEXUS Clip";
                var options = ReadStudioOptions(p, title!);
                progress(5, "Preparing clip…");
                return await ClipStudioService.ExportTrimAsync(clip.FilePath, outputPath, start, end, options, progress, ct).ConfigureAwait(false);
            }

            if (type == "recap" && p?["sessionId"] != null && p["clips"] == null && p["clipIds"] == null)
            {
                var built = BuildSessionRecapRequest(p);
                if (built.Error != null) return new StudioExportResult { Ok = false, Message = built.Error };
                var options = ReadStudioOptions(p, built.Title);
                progress(4, "Preparing session recap…");
                return await ClipStudioService.ExportRecapAsync(outputPath, built.Title, built.Lines, built.Specs, options, progress, ct).ConfigureAwait(false);
            }

            var specs = ResolveClipSpecs(p, out var specError);
            if (specError != null) return new StudioExportResult { Ok = false, Message = specError };
            var montageTitle = GetStringOrNull(p, "title") ?? (type is "recap" or "smartRecap" ? "NEXUS Recap" : "NEXUS Montage");
            var addTitleCard = GetBool(p, "addTitleCard") ?? true;
            var lines = ReadStudioStrings(p, "lines");
            if (type == "recap" && lines.Count == 0)
                lines.Add($"{specs.Count} clip{(specs.Count == 1 ? "" : "s")}");
            var videoOptions = ReadStudioOptions(p, montageTitle);
            progress(4, "Preparing export…");
            return await ClipStudioService.ExportMontageAsync(specs, outputPath, montageTitle, addTitleCard, videoOptions, lines, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new StudioExportResult { Ok = false, Message = "The export was cancelled." };
        }
        catch (Exception ex)
        {
            return new StudioExportResult { Ok = false, Message = ex.Message };
        }
    }

    // ---------- Direct exports ----------

    private async Task<object> HandleClipStudioExportAsync(string method, JsonObject? p)
    {
        if (method == "clips:exportMontage") return await ExportMontageActionAsync(p).ConfigureAwait(false);
        if (method == "clips:exportTrim") return await ExportTrimActionAsync(p).ConfigureAwait(false);
        if (method == "clips:exportRecap") return await ExportRecapActionAsync(p).ConfigureAwait(false);
        return new StudioExportResult { Ok = false, Message = "Unknown clip studio export." };
    }

    private List<MontageClipSpec> ResolveClipSpecs(JsonObject? p, out string? error)
    {
        error = null;
        var specs = new List<MontageClipSpec>();

        if (p?["clips"] is JsonArray clipNodes && clipNodes.Count > 0)
        {
            foreach (var node in clipNodes)
            {
                if (node is not JsonObject obj)
                {
                    error = "Each clip needs a clipId.";
                    return specs;
                }
                var id = GetStringOrNull(obj, "clipId") ?? GetStringOrNull(obj, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    error = "Each clip needs a clipId.";
                    return specs;
                }
                var clip = _clips.GetClipById(id!);
                if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
                {
                    error = $"Clip '{id}' was not found on disk. Rescan the clip folders and try again.";
                    return specs;
                }
                specs.Add(new MontageClipSpec
                {
                    FilePath = clip.FilePath,
                    StartSeconds = GetDouble(obj, "startSeconds"),
                    EndSeconds = GetDouble(obj, "endSeconds")
                });
            }
            return specs;
        }

        if (p?["clipIds"] is JsonArray idNodes)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in idNodes)
            {
                string? id = null;
                try { id = node?.GetValue<string>(); } catch { }
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id!)) continue;
                var clip = _clips.GetClipById(id!);
                if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
                {
                    error = $"Clip '{id}' was not found on disk. Rescan the clip folders and try again.";
                    return specs;
                }
                specs.Add(new MontageClipSpec { FilePath = clip.FilePath });
            }
            if (specs.Count == 0) error = "Choose at least one clip for the montage.";
            return specs;
        }

        var singleId = GetStringOrNull(p, "clipId");
        if (!string.IsNullOrWhiteSpace(singleId))
        {
            var clip = _clips.GetClipById(singleId!);
            if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
            {
                error = $"Clip '{singleId}' was not found on disk. Rescan the clip folders and try again.";
                return specs;
            }
            specs.Add(new MontageClipSpec
            {
                FilePath = clip.FilePath,
                StartSeconds = GetDouble(p, "startSeconds"),
                EndSeconds = GetDouble(p, "endSeconds")
            });
            return specs;
        }

        error = "Choose at least one clip for the montage.";
        return specs;
    }

    private async Task<object> ExportMontageActionAsync(JsonObject? p)
    {
        var specs = ResolveClipSpecs(p, out var error);
        if (error != null) return new StudioExportResult { Ok = false, Message = error };

        var title = (GetStringOrNull(p, "title") ?? "NEXUS Montage").Trim();
        if (title.Length == 0) title = "NEXUS Montage";
        var addTitleCard = GetBool(p, "addTitleCard") ?? true;
        var options = ReadStudioOptions(p, title);
        var lines = ReadStudioStrings(p, "lines");

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var suggested = ReadHideFileName(p)
                ? $"NEXUS-Export-{DateTime.Now:yyyyMMdd-HHmmss}.mp4"
                : $"NEXUS-Montage-{DateTime.Now:yyyy-MM-dd-HHmm}.mp4";
            outputPath = PickStudioOutputPath("Export Clip Montage", "MP4 video (*.mp4)|*.mp4", suggested);
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        return await ClipStudioService.ExportMontageAsync(specs, outputPath!, title, addTitleCard, options, lines, null, default).ConfigureAwait(false);
    }

    private async Task<object> ExportTrimActionAsync(JsonObject? p)
    {
        var id = GetString(p, "id");
        var clip = _clips.GetClipById(id);
        if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
            return new StudioExportResult { Ok = false, Message = "Clip was not found on disk. Rescan the clip folders and try again." };

        var start = GetDouble(p, "startSeconds") ?? 0;
        double? end = GetDouble(p, "endSeconds");
        if (end.HasValue && end.Value <= start)
            return new StudioExportResult { Ok = false, Message = "The end time must be longer than the start time." };

        var title = GetStringOrNull(p, "title") ?? Path.GetFileNameWithoutExtension(clip.FileName);
        if (string.IsNullOrWhiteSpace(title)) title = "NEXUS Clip";
        StudioVideoOptions? options = HasStudioOptionKeys(p) ? ReadStudioOptions(p, title!) : null;

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            string suggested;
            if (ReadHideFileName(p))
            {
                suggested = $"NEXUS-Export-{DateTime.Now:yyyyMMdd-HHmmss}.mp4";
            }
            else
            {
                var baseName = Path.GetFileNameWithoutExtension(clip.FileName);
                if (string.IsNullOrWhiteSpace(baseName)) baseName = "clip";
                suggested = $"{baseName}-trimmed.mp4";
            }
            outputPath = PickStudioOutputPath("Export Trimmed Clip", "MP4 video (*.mp4)|*.mp4", suggested);
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        return await ClipStudioService.ExportTrimAsync(clip.FilePath, outputPath!, start, end, options, null, default).ConfigureAwait(false);
    }

    private sealed class SessionRecapRequest
    {
        public string Title { get; set; } = "Session";
        public List<string> Lines { get; set; } = new();
        public List<MontageClipSpec> Specs { get; set; } = new();
        public string? Error { get; set; }
    }

    private SessionRecapRequest BuildSessionRecapRequest(JsonObject? p)
    {
        var request = new SessionRecapRequest();
        var sessionId = GetString(p, "sessionId");
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            request.Error = "Choose a session first.";
            return request;
        }

        JsonObject? recap;
        try
        {
            recap = JsonSerializer.SerializeToNode(GetSessionRecap(sessionId), JsonOpts)?.AsObject();
        }
        catch
        {
            recap = null;
        }
        if (recap?["session"] is not JsonObject session)
        {
            request.Error = "Session was not found.";
            return request;
        }

        var sessionName = session["name"]?.GetValue<string>() ?? "Session";
        var gameId = session["game"]?.GetValue<string>() ?? string.Empty;
        var gameName = GameCatalog.Get(gameId)?.Name ?? (string.IsNullOrWhiteSpace(gameId) ? "Any game" : gameId);
        var totals = recap["totals"] as JsonObject ?? new JsonObject();
        int ReadInt(JsonObject? obj, string key)
        {
            if (obj?[key] == null) return 0;
            try { return obj[key]!.GetValue<int>(); } catch { return 0; }
        }
        var games = ReadInt(totals, "games");
        var wins = ReadInt(totals, "wins");
        var kills = ReadInt(totals, "kills");
        var deaths = ReadInt(totals, "deaths");
        var assists = ReadInt(totals, "assists");
        var playedSeconds = ReadInt(totals, "playedSeconds");
        var kd = deaths > 0 ? (kills / (double)deaths).ToString("0.00") : "—";
        var lines = new List<string>
        {
            gameName,
            $"{games} game{(games == 1 ? "" : "s")} · {wins} win{(wins == 1 ? "" : "s")} · {kills} elims",
            $"K/D {kd} · {kills} K / {deaths} D / {assists} A",
            playedSeconds > 0 ? $"Play time {TimeSpan.FromSeconds(playedSeconds):h\\:mm\\:ss}" : "NEXUS session recap"
        };
        if (recap["bestMatch"] is JsonObject best)
        {
            var bestTitle = best["title"]?.GetValue<string>() ?? string.Empty;
            var line = best["line"]?.GetValue<string>() ?? string.Empty;
            var result = best["result"]?.GetValue<string>() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(bestTitle))
                lines.Add($"Best match: {bestTitle} · {result} · {line}");
        }

        var specs = new List<MontageClipSpec>();
        if (recap["clips"] is JsonArray clipNodes)
        {
            foreach (var node in clipNodes)
            {
                var path = node?["filePath"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)
                    && !specs.Any(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                    specs.Add(new MontageClipSpec { FilePath = path! });
            }
        }
        lines.Add(specs.Count > 0 ? $"{specs.Count} clip{(specs.Count == 1 ? "" : "s")}" : "No linked clips");

        request.Title = sessionName;
        request.Lines = lines;
        request.Specs = specs;
        return request;
    }

    private async Task<object> ExportRecapActionAsync(JsonObject? p)
    {
        var built = BuildSessionRecapRequest(p);
        if (built.Error != null) return new StudioExportResult { Ok = false, Message = built.Error };

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            string suggested;
            if (ReadHideFileName(p))
            {
                suggested = $"NEXUS-Export-{DateTime.Now:yyyyMMdd-HHmmss}.mp4";
            }
            else
            {
                var safeName = MakeSafePart(built.Title, 48);
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "Session";
                suggested = $"NEXUS-Recap-{safeName}.mp4";
            }
            outputPath = PickStudioOutputPath("Export Session Recap Video", "MP4 video (*.mp4)|*.mp4", suggested);
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        var options = ReadStudioOptions(p, built.Title);
        return await ClipStudioService.ExportRecapAsync(outputPath!, built.Title, built.Lines, built.Specs, options, null, default).ConfigureAwait(false);
    }

    private string PickStudioOutputPath(string title, string filter, string defaultName)
    {
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = title,
                Filter = filter,
                FileName = defaultName,
                AddExtension = true,
                OverwritePrompt = true
            };
            return sfd.ShowDialog(_window) == true ? sfd.FileName : string.Empty;
        });
    }

    private static void EnsureOutputDirectory(string outputPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        }
        catch { }
    }

    private static double? GetDouble(JsonObject? p, string key)
    {
        if (p == null || !p.ContainsKey(key) || p[key] == null) return null;
        try { return p[key]!.GetValue<double>(); }
        catch
        {
            var s = p[key]!.ToString();
            return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        }
    }
}
