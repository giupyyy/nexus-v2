using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private object ClipAnalyzeAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Missing clip id.");
        var result = _clips.AnalyzeClip(id);
        return new
        {
            ok = result.Ok,
            clipId = id,
            highlightScore = result.HighlightScore,
            peakSeconds = result.PeakSeconds,
            motionScore = result.MotionScore,
            loudnessScore = result.LoudnessScore,
            reasons = result.Reasons,
            message = result.Message
        };
    }

    private object ClipAnalyzeAllAction(JsonObject? p)
    {
        var force = GetBool(p, "force") ?? false;
        var batch = _clips.AnalyzeAllMissing(force, CancellationToken.None);
        return new
        {
            ok = true,
            analyzed = batch.Analyzed,
            failed = batch.Failed,
            remaining = batch.Remaining
        };
    }

    private object ClipSearchTextAction(JsonObject? p)
    {
        var query = GetString(p, "query");
        var limit = GetInt(p, "limit") ?? 20;
        var results = ClipTextIndexService.SearchText(_db, query, limit);
        return new
        {
            ok = true,
            query,
            results
        };
    }

    private object ClipSetTranscriptAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Missing clip id.");
        var clip = _clips.GetClipById(id) ?? throw new InvalidOperationException("Clip was not found.");
        var text = p?["text"]?.GetValue<string>() ?? string.Empty;
        ClipTextIndexService.SetManualTranscript(_db, clip.Id, text);
        return new { ok = true };
    }

    private object ClipGetTranscriptAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Missing clip id.");
        var clip = _clips.GetClipById(id) ?? throw new InvalidOperationException("Clip was not found.");
        return new
        {
            ok = true,
            clipId = clip.Id,
            text = ClipTextIndexService.GetTranscript(_db, clip.Id),
            sources = ClipTextIndexService.GetSources(_db, clip.Id)
        };
    }

    private object ClipRebuildTextIndexAction(JsonObject? p)
    {
        var includeWhisper = GetBool(p, "includeWhisper") ?? true;
        var force = GetBool(p, "force") ?? false;
        var clips = _db.GetClips();
        var result = ClipTextIndexService
            .RebuildAsync(_db, clips, includeWhisper, force, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        return new
        {
            ok = result.Ok,
            indexed = result.Indexed,
            skipped = result.Skipped,
            whisperAvailable = result.WhisperAvailable,
            message = result.Message
        };
    }

    private object ClipRefreshSmartTitlesAction()
    {
        var updated = _clips.RefreshSmartTitles();
        return new { ok = true, updated };
    }

    private object ClipSetTitleAction(JsonObject? p)
    {
        var id = GetString(p, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Missing clip id.");
        var title = p != null && p.ContainsKey("title") && p["title"] != null
            ? p["title"]!.GetValue<string>()
            : string.Empty;
        _clips.SetClipTitle(id, title);
        return new { ok = true };
    }
}
