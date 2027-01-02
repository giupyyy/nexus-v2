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
    // Routes: clips:folderCovers, clips:setFolderCover, clips:duplicates, clips:removeFromIndex,
    // clips:restoreHidden, clips:studioStatus, clips:exportMontage, clips:exportTrim, clips:exportRecap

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

    private object ClipStudioStatusAction() => new { ffmpegAvailable = ClipStudioService.IsFfmpegAvailable() };

    private async Task<object> HandleClipStudioExportAsync(string method, JsonObject? p)
    {
        if (method == "clips:exportMontage") return await ExportMontageActionAsync(p).ConfigureAwait(false);
        if (method == "clips:exportTrim") return await ExportTrimActionAsync(p).ConfigureAwait(false);
        if (method == "clips:exportRecap") return await ExportRecapActionAsync(p).ConfigureAwait(false);
        return new StudioExportResult { Ok = false, Message = "Unknown clip studio export." };
    }

    private async Task<object> ExportMontageActionAsync(JsonObject? p)
    {
        var ids = new List<string>();
        try
        {
            if (p?["clipIds"] is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    var id = node?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id!);
                }
            }
        }
        catch { }
        if (ids.Count == 0)
            return new StudioExportResult { Ok = false, Message = "Choose at least one clip for the montage." };

        var paths = new List<string>();
        foreach (var id in ids)
        {
            var clip = _clips.GetClipById(id);
            if (clip == null || string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath))
                return new StudioExportResult { Ok = false, Message = $"Clip '{id}' was not found on disk. Rescan the clip folders and try again." };
            paths.Add(clip.FilePath);
        }

        var title = (GetStringOrNull(p, "title") ?? "NEXUS Montage").Trim();
        if (title.Length == 0) title = "NEXUS Montage";
        var addTitleCard = GetBool(p, "addTitleCard") ?? true;
        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var suggested = $"NEXUS-Montage-{DateTime.Now:yyyy-MM-dd-HHmm}.mp4";
            outputPath = PickStudioOutputPath("Export Clip Montage", "MP4 video (*.mp4)|*.mp4", suggested);
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        return await ClipStudioService.ExportMontageAsync(paths, outputPath!, title, addTitleCard).ConfigureAwait(false);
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

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var baseName = Path.GetFileNameWithoutExtension(clip.FileName);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "clip";
            outputPath = PickStudioOutputPath("Export Trimmed Clip", "MP4 video (*.mp4)|*.mp4", $"{baseName}-trimmed.mp4");
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        return await ClipStudioService.ExportTrimAsync(clip.FilePath, outputPath!, start, end).ConfigureAwait(false);
    }

    private async Task<object> ExportRecapActionAsync(JsonObject? p)
    {
        var sessionId = GetString(p, "sessionId");
        if (string.IsNullOrWhiteSpace(sessionId))
            return new StudioExportResult { Ok = false, Message = "Choose a session first." };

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
            return new StudioExportResult { Ok = false, Message = "Session was not found." };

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
            var title = best["title"]?.GetValue<string>() ?? string.Empty;
            var line = best["line"]?.GetValue<string>() ?? string.Empty;
            var result = best["result"]?.GetValue<string>() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(title))
                lines.Add($"Best match: {title} · {result} · {line}");
        }

        var clipPaths = new List<string>();
        if (recap["clips"] is JsonArray clipNodes)
        {
            foreach (var node in clipNodes)
            {
                var path = node?["filePath"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && !clipPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    clipPaths.Add(path!);
            }
        }
        lines.Add(clipPaths.Count > 0 ? $"{clipPaths.Count} clip{(clipPaths.Count == 1 ? "" : "s")}" : "No linked clips");

        var outputPath = GetStringOrNull(p, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            var safeName = string.Concat(sessionName.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == ' ' ? ch : '_')).Trim();
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "Session";
            outputPath = PickStudioOutputPath("Export Session Recap Video", "MP4 video (*.mp4)|*.mp4", $"NEXUS-Recap-{safeName}.mp4");
            if (string.IsNullOrWhiteSpace(outputPath))
                return new StudioExportResult { Ok = false, Message = "Export cancelled." };
        }
        EnsureOutputDirectory(outputPath);
        return await ClipStudioService.ExportRecapAsync(outputPath!, sessionName, lines, clipPaths).ConfigureAwait(false);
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
