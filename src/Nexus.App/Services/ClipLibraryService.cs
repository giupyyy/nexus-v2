using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ClipScanProgress
{
    public bool Running { get; set; }
    public string State { get; set; } = "idle"; // idle | running | done | error
    public int Total { get; set; }
    public int Done { get; set; }
    public int Changed { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public string CurrentFile { get; set; } = string.Empty;
    public string StartedAtUtc { get; set; } = string.Empty;
    public string FinishedAtUtc { get; set; } = string.Empty;
    public string LastError { get; set; } = string.Empty;
}

public sealed class LinkRecheckResult
{
    public int Kept { get; set; }
    public int Corrected { get; set; }
    public int FlaggedForReview { get; set; }
    public int ManualSkipped { get; set; }
}

public sealed class ClipAnalysisBatchResult
{
    public int Analyzed { get; set; }
    public int Failed { get; set; }
    public int Remaining { get; set; }
}

public sealed class ClipLibraryService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".m4v"
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly object _scanGate = new();
    private readonly object _progressLock = new();
    private ClipScanProgress _progress = new();

    public ClipLibraryService(DatabaseService db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    private sealed class ClipTarget
    {
        public string? MatchId { get; set; }
        public string? TrackedMatchId { get; set; }
        public string? SessionId { get; set; }
        public string SessionName { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string CombinedLabel { get; set; } = string.Empty;
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
    }

    // ---------- Scan progress ----------

    public ClipScanProgress GetScanProgress()
    {
        lock (_progressLock)
        {
            return new ClipScanProgress
            {
                Running = _progress.Running,
                State = _progress.State,
                Total = _progress.Total,
                Done = _progress.Done,
                Changed = _progress.Changed,
                Skipped = _progress.Skipped,
                Failed = _progress.Failed,
                CurrentFile = _progress.CurrentFile,
                StartedAtUtc = _progress.StartedAtUtc,
                FinishedAtUtc = _progress.FinishedAtUtc,
                LastError = _progress.LastError
            };
        }
    }

    private void BeginScan()
    {
        lock (_progressLock)
        {
            _progress = new ClipScanProgress
            {
                Running = true,
                State = "running",
                StartedAtUtc = DateTime.UtcNow.ToString("O")
            };
        }
    }

    private void FinishScan(string? error = null)
    {
        lock (_progressLock)
        {
            _progress.Running = false;
            _progress.State = string.IsNullOrWhiteSpace(error) ? "done" : "error";
            _progress.LastError = error ?? string.Empty;
            _progress.CurrentFile = string.Empty;
            _progress.FinishedAtUtc = DateTime.UtcNow.ToString("O");
        }
    }

    public void ReportScanError(string message)
    {
        lock (_progressLock)
        {
            if (!_progress.Running) return;
        }
        FinishScan(message);
    }

    private void UpdateProgress(Action<ClipScanProgress> update)
    {
        lock (_progressLock)
        {
            if (_progress.Running) update(_progress);
        }
    }

    // ---------- Scan ----------

    public ClipScanProgress StartScanInBackground(bool autoLink)
    {
        lock (_scanGate)
        {
            lock (_progressLock)
            {
                if (_progress.Running) return GetScanProgress();
            }
            BeginScan();
        }
        _ = Task.Run(() =>
        {
            try { RunScan(autoLink); }
            catch (Exception ex) { FinishScan(ex.Message); }
        });
        return GetScanProgress();
    }

    public List<ClipRecord> ScanAndRefresh(bool autoLink = false)
    {
        lock (_scanGate)
        {
            lock (_progressLock)
            {
                if (_progress.Running) return GetAllWithSuggestions();
            }
            BeginScan();
        }
        try
        {
            return RunScan(autoLink);
        }
        catch (Exception ex)
        {
            FinishScan(ex.Message);
            throw;
        }
    }

    private List<ClipRecord> RunScan(bool autoLink)
    {
        var configuredRoots = _settings.Current.ClipFolders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var folders = configuredRoots.Where(Directory.Exists).ToList();
        var configuredSet = new HashSet<string>(configuredRoots, StringComparer.OrdinalIgnoreCase);
        var scannedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingByPath = _db.GetClips()
            .GroupBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var excludedPaths = new HashSet<string>(_db.GetClipExclusions().Select(SafeFullPath), StringComparer.OrdinalIgnoreCase);

        foreach (var root in folders)
        {
            var rootName = new DirectoryInfo(root).Name;
            List<string> files;
            try
            {
                // Materialize inside the try so one unreadable subfolder cannot abort the whole scan.
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.None
                };
                files = Directory.EnumerateFiles(root, "*.*", enumOptions)
                    .Where(p => SupportedExtensions.Contains(Path.GetExtension(p)) && !excludedPaths.Contains(SafeFullPath(p)))
                    .ToList();
                scannedRoots.Add(root);
            }
            catch
            {
                continue;
            }

            UpdateProgress(p => p.Total += files.Count);
            foreach (var filePath in files)
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    existingPaths.Add(fi.FullName);
                    UpdateProgress(p =>
                    {
                        p.CurrentFile = fi.Name;
                        p.Done++;
                    });

                    var relative = Path.GetRelativePath(root, fi.FullName);
                    var dirPart = Path.GetDirectoryName(relative);
                    var folderGroup = string.IsNullOrWhiteSpace(dirPart) || dirPart == "."
                        ? rootName
                        : $"{dirPart.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]}";
                    var modifiedIso = fi.LastWriteTimeUtc.ToString("O");
                    existingByPath.TryGetValue(fi.FullName, out var existing);

                    // Read the clip's own recorded time and length and hash it only when the file is new or changed.
                    var unchanged = existing != null
                        && existing.FileSizeBytes == fi.Length
                        && string.Equals(existing.ModifiedAtUtc, modifiedIso, StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(existing.InspectedUtc);
                    if (unchanged)
                    {
                        if (!string.Equals(existing!.FolderGroup, folderGroup, StringComparison.Ordinal)
                            || !string.Equals(existing.SourceRoot, root, StringComparison.Ordinal))
                        {
                            existing.FolderGroup = folderGroup;
                            existing.SourceRoot = root;
                            _db.UpsertClip(existing);
                        }
                        UpdateProgress(p => p.Skipped++);
                        continue;
                    }

                    var media = ClipMediaInspector.Inspect(fi.FullName);
                    var contentHash = ComputeFileHash(fi.FullName);
                    var manualTime = existing != null && string.Equals(existing.TimeSource, "manual", StringComparison.OrdinalIgnoreCase);
                    var mediaRecorded = media.RecordedAtUtc?.ToUniversalTime().ToString("O");
                    var record = new ClipRecord
                    {
                        Id = existing?.Id ?? StableId(fi.FullName),
                        FileName = fi.Name,
                        FilePath = fi.FullName,
                        FolderGroup = folderGroup,
                        SourceRoot = root,
                        FileSizeBytes = fi.Length,
                        CreatedAtUtc = fi.CreationTimeUtc.ToString("O"),
                        ModifiedAtUtc = modifiedIso,
                        RecordedAtUtc = manualTime ? existing!.RecordedAtUtc : mediaRecorded,
                        RecordedTimeSource = manualTime ? "manual" : (mediaRecorded != null ? "video" : null),
                        TimeSource = manualTime ? "manual" : (mediaRecorded != null ? "video" : "file"),
                        DurationSeconds = media.DurationSeconds ?? (manualTime ? existing?.DurationSeconds : null),
                        ContentHash = contentHash,
                        InspectedUtc = DateTime.UtcNow.ToString("O")
                    };
                    _db.UpsertClip(record);
                    UpdateProgress(p => p.Changed++);
                }
                catch
                {
                    UpdateProgress(p => p.Failed++);
                    // Skip unreadable files
                }
            }
        }

        _db.RemoveMissingClips(configuredSet, scannedRoots, existingPaths);
        var clips = GetAllWithSuggestions();
        if (autoLink)
        {
            var linked = ApplySuggestions(clips);
            if (linked > 0) clips = GetAllWithSuggestions();
        }
        FinishScan();
        // Local, opt-in background work: never blocks the scan result and never leaves this PC.
        try
        {
            if (_settings.Current.ClipLocalAnalysisEnabled)
                _ = Task.Run(() => AnalyzeAllMissing(force: false));
            if (_settings.Current.ClipTextSearchEnabled)
                _ = Task.Run(() => ClipTextIndexService.RebuildAsync(_db, _db.GetClips(), includeWhisper: true, force: false, CancellationToken.None));
        }
        catch { }
        return clips;
    }

    private static string? ComputeFileHash(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
            var hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    // ---------- Queries and link suggestions ----------

    private static void NormalizeClips(IEnumerable<ClipRecord> clips)
    {
        foreach (var clip in clips)
        {
            if (string.IsNullOrWhiteSpace(clip.RecordedAtUtc))
                clip.TimeSource = "file";
            else if (string.Equals(clip.RecordedTimeSource, "manual", StringComparison.OrdinalIgnoreCase))
                clip.TimeSource = "manual";
            else
                clip.TimeSource = "video";

            var hasLink = !string.IsNullOrEmpty(clip.MatchId)
                || !string.IsNullOrEmpty(clip.TrackedMatchId)
                || !string.IsNullOrEmpty(clip.SessionId);
            if (!hasLink)
            {
                clip.LinkSource = null;
            }
            else if (string.IsNullOrWhiteSpace(clip.LinkSource))
            {
                clip.LinkSource = "legacy";
            }
        }
    }

    /// <summary>
    /// Adds a review flag for weak links that use file time only (unless the user linked them by hand)
    /// and for unlinked file-time clips that have a nearby replay suggestion.
    /// </summary>
    private static void ApplyReviewFlags(IEnumerable<ClipRecord> clips)
    {
        foreach (var clip in clips)
        {
            if (clip.NeedsReview && !string.IsNullOrWhiteSpace(clip.ReviewReason)) continue;
            if (string.Equals(clip.LinkSource, "manual", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(clip.TimeSource, "file", StringComparison.OrdinalIgnoreCase)) continue;
            var linked = !string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId) || !string.IsNullOrEmpty(clip.SessionId);
            if (linked)
            {
                clip.NeedsReview = true;
                clip.ReviewReason = "Linked using file time only. Set the clip time or confirm the link.";
            }
            else if (!string.IsNullOrEmpty(clip.SuggestedMatchId) || !string.IsNullOrEmpty(clip.SuggestedTrackedMatchId))
            {
                clip.NeedsReview = true;
                clip.ReviewReason = "Uses file time only. Set the clip time or link it by hand.";
            }
        }
    }

    public List<ClipRecord> GetAllWithSuggestions()
    {
        var clips = _db.GetClips();
        NormalizeClips(clips);
        var targets = BuildTargets();

        foreach (var clip in clips)
        {
            clip.MediaUrl = MediaUrl(clip.Id);

            if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId) || clip.LinkExcluded)
                continue;
            if (targets.Count == 0) continue;

            var clipRange = ResolveClipRange(clip);
            if (clipRange == null) continue;

            var best = FindBestTarget(targets, clipRange.Value);
            if (best == null) continue;

            clip.SuggestedSessionId = best.SessionId;
            clip.SuggestedSessionName = best.SessionName;
            clip.SuggestedMatchId = best.TrackedMatchId ?? best.MatchId;
            clip.SuggestedMatchLabel = best.CombinedLabel;
            clip.SuggestedTrackedMatchId = best.TrackedMatchId;
        }

        ApplySmartSuggestions(clips);

        // Content duplicates are shown and counted once.
        var visible = ClipCollectionHelper.CollapseDuplicates(clips);
        ApplyReviewFlags(visible);
        return visible;
    }

    public ClipRecord? GetClipById(string id)
    {
        var clip = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (clip == null) return null;
        NormalizeClips(new[] { clip });
        ApplySmartSuggestions(new[] { clip });
        clip.MediaUrl = MediaUrl(clip.Id);
        return clip;
    }

    // ---------- Smart titles/tags from linked matches ----------

    private static readonly HashSet<string> TacticalGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "valorant", "cs2", "counterstrike", "counter-strike", "counter-strike 2", "lol", "leagueoflegends", "league of legends", "dota2"
    };

    private static string GameDisplayName(string? raw)
    {
        var game = (raw ?? string.Empty).Trim();
        if (game.Length == 0) return string.Empty;
        return game.ToLowerInvariant() switch
        {
            "fortnite" => "Fortnite",
            "valorant" => "Valorant",
            "cs2" or "counterstrike" or "counter-strike" or "counter-strike-2" => "Counter-Strike 2",
            "lol" or "leagueoflegends" or "league of legends" => "League of Legends",
            "dota2" or "dota" => "Dota 2",
            "pubg" or "battlegrounds" => "PUBG: Battlegrounds",
            "rocketleague" or "rocket league" => "Rocket League",
            "apex" => "Apex Legends",
            "overwatch" => "Overwatch",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(game.Replace('-', ' '))
        };
    }

    private static string SlugToken(string? value)
    {
        var clean = (value ?? string.Empty).Trim().ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (var ch in clean)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (ch == ' ' || ch == '-' || ch == '_' || ch == ':')
            {
                if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            }
        }
        return sb.ToString().Trim('-');
    }

    private (string Title, string Tags) ComputeSmartMetadata(ClipRecord clip)
    {
        string gameRaw = string.Empty;
        string game = string.Empty;
        bool isWin = false;
        bool hasLoss = false;
        int? placement = null;
        int? primary = null; // eliminations / kills
        int? deaths = null;
        int? assists = null;
        bool tactical = false;

        if (!string.IsNullOrWhiteSpace(clip.MatchId))
        {
            var match = _db.GetMatchById(clip.MatchId);
            if (match == null) return (string.Empty, string.Empty);
            var session = !string.IsNullOrWhiteSpace(match.SessionId) ? _db.GetSessionById(match.SessionId) : null;
            gameRaw = (session?.Game ?? string.Empty).Trim();
            placement = match.Placement;
            isWin = placement == 1;
            hasLoss = placement.HasValue && placement.Value > 1;
            primary = match.Eliminations;
            deaths = match.Deaths;
            assists = match.Assists;
            game = GameDisplayName(gameRaw);
            tactical = TacticalGames.Contains(gameRaw) || TacticalGames.Contains(game);
        }
        else if (!string.IsNullOrWhiteSpace(clip.TrackedMatchId))
        {
            var tracked = _db.GetTrackedMatchById(clip.TrackedMatchId);
            if (tracked == null) return (string.Empty, string.Empty);
            gameRaw = (tracked.Game ?? string.Empty).Trim();
            placement = tracked.Placement;
            isWin = tracked.Win == true || placement == 1;
            hasLoss = tracked.Win == false || (placement.HasValue && placement.Value > 1);
            primary = tracked.Kills;
            deaths = tracked.Deaths;
            assists = tracked.Assists;
            game = GameDisplayName(gameRaw);
            if (game.Length == 0) game = GameDisplayName(tracked.Label);
            tactical = TacticalGames.Contains(gameRaw) || TacticalGames.Contains(game);
        }
        else
        {
            return (string.Empty, string.Empty);
        }

        if (game.Length == 0) game = "Match";
        var parts = new List<string> { game };
        if (isWin) parts.Add("Win");
        else if (hasLoss)
        {
            if (placement.HasValue && placement.Value > 1) parts.Add("#" + placement.Value);
            else parts.Add("Loss");
        }

        string? performance = null;
        if (tactical)
        {
            if (primary.HasValue || deaths.HasValue || assists.HasValue)
            {
                if (deaths.HasValue || assists.HasValue)
                    performance = $"{primary ?? 0}/{deaths ?? 0}/{assists ?? 0}";
                else
                    performance = $"{primary ?? 0} kills";
            }
        }
        else if (primary.HasValue)
        {
            performance = $"{primary.Value} elims";
        }
        if (!string.IsNullOrWhiteSpace(performance)) parts.Add(performance!);
        if (parts.Count == 1) parts.Add("Match");

        var title = string.Join(" · ", parts);
        var tags = new List<string>();
        var gameTag = SlugToken(gameRaw.Length > 0 ? gameRaw : game);
        if (gameTag.Length > 0) tags.Add(gameTag);
        if (isWin) tags.Add("win");
        else if (hasLoss) tags.Add("loss");
        if (!string.IsNullOrWhiteSpace(performance))
        {
            if (tactical && performance!.Contains('/')) tags.Add(performance.Replace('/', '-'));
            else if (tactical) tags.Add(performance.Split(' ')[0] + "-kills");
            else tags.Add($"{primary}-elims");
        }
        var tagString = string.Join(", ", tags.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        return (title, tagString);
    }

    private void ApplySmartSuggestions(IEnumerable<ClipRecord> clips)
    {
        foreach (var clip in clips)
        {
            var (title, tags) = ComputeSmartMetadata(clip);
            clip.SuggestedTitle = title;
            clip.SuggestedTags = tags;
        }
    }

    /// <summary>Fills empty titles and tags for linked clips from match data. Never overrides user text.</summary>
    public int RefreshSmartTitles()
    {
        var updated = 0;
        foreach (var clip in _db.GetClips())
        {
            if (string.IsNullOrWhiteSpace(clip.MatchId) && string.IsNullOrWhiteSpace(clip.TrackedMatchId)) continue;
            var (title, tags) = ComputeSmartMetadata(clip);
            var changed = false;
            if (string.IsNullOrWhiteSpace(clip.Title) && !string.IsNullOrWhiteSpace(title))
                changed |= _db.SetClipTitleIfEmpty(clip.Id, title);
            if (string.IsNullOrWhiteSpace(clip.Tags) && !string.IsNullOrWhiteSpace(tags))
                changed |= _db.SetClipTagsIfEmpty(clip.Id, tags);
            if (changed) updated++;
        }
        return updated;
    }

    public bool SetClipTitle(string id, string? title)
    {
        var existing = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing == null) throw new InvalidOperationException("Clip was not found.");
        _db.UpdateClipTitle(existing.Id, title);
        return true;
    }

    private void ApplySmartMetadataIfEmpty(string id)
    {
        var updated = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (updated == null) return;
        var (title, tags) = ComputeSmartMetadata(updated);
        if (string.IsNullOrWhiteSpace(updated.Title) && !string.IsNullOrWhiteSpace(title))
            _db.SetClipTitleIfEmpty(id, title);
        if (string.IsNullOrWhiteSpace(updated.Tags) && !string.IsNullOrWhiteSpace(tags))
            _db.SetClipTagsIfEmpty(id, tags);
    }

    // ---------- Local highlight analysis ----------

    /// <summary>Analyzes one clip locally and saves the highlight score and peak time.</summary>
    public ClipAnalysisResult AnalyzeClip(string id)
    {
        var clip = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (clip == null) return new ClipAnalysisResult { Ok = false, Message = "Clip was not found." };
        var result = ClipAnalysisService.AnalyzeAsync(clip.FilePath).GetAwaiter().GetResult();
        if (result.Ok)
        {
            _db.SaveClipAnalysis(clip.Id, result.MotionScore, result.LoudnessScore, result.HighlightScore, result.PeakSeconds, result.Reasons);
        }
        return result;
    }

    /// <summary>Analyzes every clip without a saved analysis (or all clips when force is true).</summary>
    public ClipAnalysisBatchResult AnalyzeAllMissing(bool force = false, CancellationToken ct = default)
    {
        var result = new ClipAnalysisBatchResult();
        var clips = _db.GetClips();
        var existing = force
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(_db.GetAllClipAnalyses().Keys, StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in clips)
        {
            if (ct.IsCancellationRequested) break;
            if (!force && existing.Contains(clip.Id)) continue;
            if (string.IsNullOrWhiteSpace(clip.FilePath) || !File.Exists(clip.FilePath)) { result.Failed++; continue; }
            if (!seenPaths.Add(clip.FilePath)) continue;
            var analysis = ClipAnalysisService.AnalyzeAsync(clip.FilePath, ct).GetAwaiter().GetResult();
            if (analysis.Ok)
            {
                _db.SaveClipAnalysis(clip.Id, analysis.MotionScore, analysis.LoudnessScore, analysis.HighlightScore, analysis.PeakSeconds, analysis.Reasons);
                result.Analyzed++;
            }
            else
            {
                result.Failed++;
            }
        }
        var after = _db.GetAllClipAnalyses();
        result.Remaining = _db.GetClips().Count(c => !after.ContainsKey(c.Id));
        return result;
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    // ---------- Folder covers ----------

    /// <summary>Chosen cover clip for each folder (folder name -> clip id). Empty value means use the newest clip.</summary>
    public Dictionary<string, string> GetFolderCovers()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stored = _settings.Current.ClipFolderCovers;
        if (stored == null) return result;
        foreach (var pair in stored)
        {
            var folder = (pair.Key ?? string.Empty).Trim();
            var clip = (pair.Value ?? string.Empty).Trim();
            if (folder.Length > 0 && clip.Length > 0) result[folder] = clip;
        }
        return result;
    }

    /// <summary>Sets or clears the cover clip of one folder. Clip files are never changed.</summary>
    public void SetFolderCover(string folder, string? clipId)
    {
        var folderName = (folder ?? string.Empty).Trim();
        if (folderName.Length == 0) return;
        var covers = GetFolderCovers();
        var id = (clipId ?? string.Empty).Trim();
        if (id.Length == 0)
        {
            covers.Remove(folderName);
            SaveFolderCovers(covers);
            return;
        }

        var clip = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (clip == null) throw new InvalidOperationException("The clip was not found.");
        var actualFolder = (clip.FolderGroup ?? string.Empty).Trim();
        if (!string.Equals(actualFolder, folderName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The clip does not belong to that folder.");

        covers.Remove(folderName);
        covers[actualFolder.Length > 0 ? actualFolder : folderName] = clip.Id;
        SaveFolderCovers(covers);
    }

    private void SaveFolderCovers(Dictionary<string, string> covers)
    {
        _settings.Current.ClipFolderCovers = new Dictionary<string, string>(covers, StringComparer.OrdinalIgnoreCase);
        _settings.Save(_settings.Current);
    }

    // ---------- Remove from index, hidden copies and duplicates ----------

    /// <summary>Removes a clip from the index only. The video file on disk stays untouched and future scans skip it.</summary>
    public bool RemoveClipFromIndex(string id)
    {
        var clip = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (clip == null) return false;
        _db.RemoveClipFromIndex(clip.Id);
        var covers = GetFolderCovers();
        var changed = false;
        foreach (var key in covers.Where(pair => string.Equals(pair.Value, clip.Id, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToList())
        {
            covers.Remove(key);
            changed = true;
        }
        if (changed) SaveFolderCovers(covers);
        return true;
    }

    public List<ClipRecord> GetHiddenClips() => _db.GetClipExclusionRecords();

    /// <summary>Clears the hidden list so the next scan can index those files again. Returns how many entries were restored.</summary>
    public int RestoreHiddenClips() => _db.ClearClipExclusions();

    /// <summary>All content-hash duplicate groups that have more than one real file copy.</summary>
    public List<ClipDuplicateGroup> GetDuplicateGroups()
    {
        var clips = _db.GetClips();
        NormalizeClips(clips);
        ClipCollectionHelper.CollapseDuplicates(clips);
        var groups = new List<ClipDuplicateGroup>();
        foreach (var group in clips
            .Where(c => !string.IsNullOrWhiteSpace(c.ContentHash))
            .GroupBy(c => c.ContentHash!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var copies = group.ToList();
            if (copies.Select(c => c.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1) continue;
            var primary = copies.FirstOrDefault(c => c.DuplicateCount > 0 && string.IsNullOrEmpty(c.DuplicateOfClipId))
                ?? copies.OrderByDescending(c => c.DuplicateCount).First();
            foreach (var copy in copies)
            {
                copy.MediaUrl = MediaUrl(copy.Id);
            }
            copies = copies
                .OrderByDescending(c => ReferenceEquals(c, primary))
                .ThenBy(c => c.FolderGroup, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            groups.Add(new ClipDuplicateGroup
            {
                ContentHash = group.Key,
                PrimaryClipId = primary.Id,
                Copies = copies
            });
        }
        return groups
            .OrderByDescending(g => g.Copies.Count)
            .ThenBy(g => g.Copies.FirstOrDefault()?.FolderGroup ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<ClipLinkCandidate> GetClipLinkCandidates(string clipId)
    {
        var clip = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, clipId, StringComparison.OrdinalIgnoreCase));
        if (clip == null) return new List<ClipLinkCandidate>();
        NormalizeClips(new[] { clip });
        var targets = BuildTargets();
        var range = ResolveClipRange(clip);
        var list = new List<ClipLinkCandidate>();
        foreach (var target in targets)
        {
            var duration = (int)Math.Max(1, Math.Round((target.End - target.Start).TotalSeconds));
            var candidate = new ClipLinkCandidate
            {
                TargetId = target.TrackedMatchId ?? target.MatchId ?? string.Empty,
                TargetType = target.TrackedMatchId != null ? "tracked" : "match",
                Label = target.Label,
                SessionId = target.SessionId ?? string.Empty,
                SessionName = target.SessionName,
                StartUtc = target.Start.ToUniversalTime().ToString("O"),
                EndUtc = target.End.ToUniversalTime().ToString("O"),
                DurationSeconds = duration,
                IsCurrent = (!string.IsNullOrEmpty(clip.MatchId) && string.Equals(clip.MatchId, target.MatchId, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(clip.TrackedMatchId) && string.Equals(clip.TrackedMatchId, target.TrackedMatchId, StringComparison.OrdinalIgnoreCase))
            };

            if (range == null)
            {
                candidate.Relation = "no-time";
                candidate.GapSeconds = null;
            }
            else if (Overlaps(target.Start, target.End, range.Value))
            {
                candidate.Relation = "overlaps";
                candidate.GapSeconds = null;
                if (!range.Value.IsPoint)
                {
                    var start = range.Value.Start > target.Start ? range.Value.Start : target.Start;
                    var end = range.Value.End < target.End ? range.Value.End : target.End;
                    candidate.OverlapSeconds = (int)Math.Max(0, Math.Round((end - start).TotalSeconds));
                }
            }
            else
            {
                candidate.Relation = range.Value.Start < target.Start ? "before" : "after";
                double gap = range.Value.IsPoint
                    ? (range.Value.Start < target.Start ? (target.Start - range.Value.Start).TotalSeconds : (range.Value.Start - target.End).TotalSeconds)
                    : (range.Value.End <= target.Start ? (target.Start - range.Value.End).TotalSeconds : (range.Value.Start - target.End).TotalSeconds);
                candidate.GapSeconds = (int)Math.Max(0, Math.Round(gap));
            }
            list.Add(candidate);
        }

        return list
            .OrderBy(c => c.Relation == "overlaps" ? 0 : c.Relation == "no-time" ? 2 : 1)
            .ThenByDescending(c => c.OverlapSeconds)
            .ThenBy(c => c.GapSeconds ?? int.MaxValue)
            .ThenBy(c => c.StartUtc, StringComparer.Ordinal)
            .ToList();
    }

    // ---------- Manual edits ----------

    public void UpdateClip(string id, string? matchId, bool isFavorite, string tags, string notes, bool unlink = false)
    {
        var existing = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing == null) return;

        var targetId = string.IsNullOrWhiteSpace(matchId) ? null : matchId.Trim();
        if (targetId == null)
        {
            if (unlink)
            {
                _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
                // Explicit Remove link also removes tracked/session-time links and keeps it unlinked.
                _db.UpdateClipLink(id, null, null, null, true, null);
                ApplySmartMetadataIfEmpty(id);
                return;
            }
            if (!string.IsNullOrEmpty(existing.TrackedMatchId)
                || (string.IsNullOrEmpty(existing.MatchId) && !string.IsNullOrEmpty(existing.SessionId)))
            {
                // Keep tracked/session links when the user only edits favorite, tags or notes.
                _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
                ApplySmartMetadataIfEmpty(id);
                return;
            }
            _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
            _db.UpdateClipLink(id, null, null, null, true, null);
            ApplySmartMetadataIfEmpty(id);
            return;
        }

        var archived = _db.GetMatchById(targetId);
        if (archived != null)
        {
            _db.UpdateClipMetadata(id, targetId, isFavorite, tags, notes);
            _db.UpdateClipLink(id, targetId, archived.SessionId, null, false, "manual");
            ApplySmartMetadataIfEmpty(id);
            return;
        }

        if (_db.TrackedMatchExists(targetId))
        {
            var sessionId = _db.GetTrackedMatchSessionId(targetId);
            _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
            _db.UpdateClipLink(id, null, sessionId, targetId, false, "manual");
            ApplySmartMetadataIfEmpty(id);
            return;
        }

        _db.UpdateClipMetadata(id, targetId, isFavorite, tags, notes);
        _db.UpdateClipLink(id, targetId, null, null, false, "manual");
        ApplySmartMetadataIfEmpty(id);
    }

    /// <summary>Sets a manual clip start time (UTC ISO), or clears the override when null and re-reads the video.</summary>
    public void UpdateClipTime(string id, string? recordedAtUtc)
    {
        var existing = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing == null) throw new InvalidOperationException("Clip was not found.");

        if (string.IsNullOrWhiteSpace(recordedAtUtc))
        {
            var media = ClipMediaInspector.Inspect(existing.FilePath);
            var rec = media.RecordedAtUtc?.ToUniversalTime().ToString("O");
            _db.UpdateClipTime(id, rec, rec != null ? "video" : null, media.DurationSeconds);
        }
        else
        {
            if (!DateTime.TryParse(recordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                throw new InvalidOperationException("Enter a valid clip time.");
            var utc = parsed.ToUniversalTime();
            if (utc.Year < 2000 || utc.Year > 2100)
                throw new InvalidOperationException("Clip time must be between 2000 and 2100.");
            _db.UpdateClipTime(id, utc.ToString("O"), "manual");
        }

        RecheckAutomaticLinks(includeLegacy: false);
        if (_settings.Current.ClipAutoLink)
            AutoLinkSuggestedClips();
    }

    public int AutoLinkSuggestedClips()
    {
        var clips = GetAllWithSuggestions();
        return ApplySuggestions(clips);
    }

    // ---------- Recheck old automatic links ----------

    /// <summary>
    /// Runs once after the update that added exact linking. Old automatic links are rechecked against
    /// exact replay time. Manual links are never changed; old links that no longer match move to Needs review.
    /// </summary>
    public void EnsureExactLinkRecheck()
    {
        if (_settings.Current.ClipExactLinkRecheckDone) return;
        RecheckAutomaticLinks(includeLegacy: true);
        _settings.Current.ClipExactLinkRecheckDone = true;
        _settings.Save(_settings.Current);
    }

    public LinkRecheckResult RecheckAutomaticLinks(bool includeLegacy = true)
    {
        var result = new LinkRecheckResult();
        var targets = BuildTargets();
        var sessions = _db.GetSessions()
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var clips = _db.GetClips();
        NormalizeClips(clips);

        foreach (var clip in clips)
        {
            var hasLink = !string.IsNullOrEmpty(clip.MatchId)
                || !string.IsNullOrEmpty(clip.TrackedMatchId)
                || !string.IsNullOrEmpty(clip.SessionId);
            var source = clip.LinkSource;
            if (string.Equals(source, "manual", StringComparison.OrdinalIgnoreCase))
            {
                if (hasLink) result.ManualSkipped++;
                continue;
            }
            if (!hasLink) continue;
            if (string.Equals(source, "legacy", StringComparison.OrdinalIgnoreCase) && !includeLegacy) continue;

            // File-time links are weak: move automatic ones to review instead of trusting them.
            if (string.Equals(clip.TimeSource, "file", StringComparison.OrdinalIgnoreCase))
            {
                _db.UpdateClipLink(clip.Id, null, null, null, false, null);
                _db.SetClipReview(clip.Id, true, "Uses file time only. Set the clip time or link it by hand.");
                result.FlaggedForReview++;
                continue;
            }

            var range = ResolveClipRange(clip);
            if (range == null)
            {
                _db.UpdateClipLink(clip.Id, null, null, null, false, null);
                _db.SetClipReview(clip.Id, true, "Clip time is missing. Set the clip time or link it by hand.");
                result.FlaggedForReview++;
                continue;
            }

            if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId))
            {
                var current = targets.FirstOrDefault(t =>
                    (!string.IsNullOrEmpty(clip.MatchId) && string.Equals(t.MatchId, clip.MatchId, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(clip.TrackedMatchId) && string.Equals(t.TrackedMatchId, clip.TrackedMatchId, StringComparison.OrdinalIgnoreCase)));
                if (current != null && Overlaps(current.Start, current.End, range.Value))
                {
                    if (!string.Equals(clip.LinkSource, "auto", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(clip.SessionId, current.SessionId, StringComparison.OrdinalIgnoreCase)
                        || clip.LinkExcluded)
                    {
                        _db.UpdateClipLink(clip.Id, current.MatchId, current.SessionId, current.TrackedMatchId, false, "auto");
                    }
                    result.Kept++;
                    continue;
                }

                var best = FindBestTarget(targets, range.Value);
                if (best != null)
                {
                    _db.UpdateClipLink(clip.Id, best.MatchId, best.SessionId, best.TrackedMatchId, false, "auto");
                    result.Corrected++;
                }
                else
                {
                    _db.UpdateClipLink(clip.Id, null, null, null, false, null);
                    _db.SetClipReview(clip.Id, true, "Old automatic link did not overlap the replay time. Pick the right replay or set the clip time.");
                    result.FlaggedForReview++;
                }
                continue;
            }

            // Session-only automatic link.
            if (!string.IsNullOrEmpty(clip.SessionId) && sessions.TryGetValue(clip.SessionId, out var session)
                && TryGetSessionRange(session, targets, out var sessionStart, out var sessionEnd))
            {
                var best = FindBestTarget(targets, range.Value);
                if (best != null)
                {
                    _db.UpdateClipLink(clip.Id, best.MatchId, best.SessionId, best.TrackedMatchId, false, "auto");
                    result.Corrected++;
                }
                else if (Overlaps(sessionStart, sessionEnd, range.Value))
                {
                    if (!string.Equals(clip.LinkSource, "auto", StringComparison.OrdinalIgnoreCase) || clip.LinkExcluded)
                        _db.UpdateClipLink(clip.Id, null, session.Id, null, false, "auto");
                    result.Kept++;
                }
                else
                {
                    _db.UpdateClipLink(clip.Id, null, null, null, false, null);
                    _db.SetClipReview(clip.Id, true, "Old session link is outside the session time. Pick the right replay or set the clip time.");
                    result.FlaggedForReview++;
                }
            }
            else
            {
                _db.UpdateClipLink(clip.Id, null, null, null, false, null);
                _db.SetClipReview(clip.Id, true, "Linked session was not found. Pick the right replay or set the clip time.");
                result.FlaggedForReview++;
            }
        }

        RefreshSmartTitles();
        return result;
    }

    // ---------- Session clips ----------

    /// <summary>
    /// Returns the clips linked to a session (by archived match, tracked match or exact session time).
    /// When autoLink is on, unlinked clips with exact video or manual time that overlap a replay or the session are linked first.
    /// </summary>
    public List<ClipRecord> GetSessionClips(string sessionId, bool autoLink = true)
    {
        var result = new List<ClipRecord>();
        if (string.IsNullOrWhiteSpace(sessionId)) return result;
        var session = _db.GetSessionById(sessionId);
        if (session == null) return result;

        var targets = BuildTargets(sessionId, out var archivedIds, out var trackedIds);

        if (autoLink && TryGetSessionRange(session, targets, out var sessionStart, out var sessionEnd))
        {
            foreach (var clip in _db.GetClips())
            {
                if (clip.LinkExcluded) continue;
                if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId)) continue;
                if (!string.IsNullOrEmpty(clip.SessionId)) continue;
                if (clip.NeedsReview) continue;

                var timeSource = string.IsNullOrWhiteSpace(clip.RecordedAtUtc)
                    ? "file"
                    : (string.Equals(clip.RecordedTimeSource, "manual", StringComparison.OrdinalIgnoreCase) ? "manual" : "video");
                // Do not turn file-time-only clips into silent links; they stay in Needs review.
                if (timeSource == "file") continue;

                var clipRange = ResolveClipRange(clip);
                if (clipRange == null) continue;

                // Link to the exact replay whose real time range overlaps the clip.
                var best = FindBestTarget(targets, clipRange.Value);
                if (best?.TrackedMatchId != null)
                {
                    _db.UpdateClipLink(clip.Id, null, sessionId, best.TrackedMatchId, false, "auto");
                    continue;
                }
                if (best?.MatchId != null)
                {
                    _db.UpdateClipLink(clip.Id, best.MatchId, sessionId, null, false, "auto");
                    continue;
                }

                // No replay covers the clip. Link to the session only when the clip is inside the real session time.
                if (Overlaps(sessionStart, sessionEnd, clipRange.Value))
                    _db.UpdateClipLink(clip.Id, null, sessionId, null, false, "auto");
            }
        }

        if (autoLink) RefreshSmartTitles();
        var allClips = _db.GetClips();
        NormalizeClips(allClips);
        foreach (var clip in allClips)
        {
            var linked = string.Equals(clip.SessionId, sessionId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(clip.MatchId) && archivedIds.Contains(clip.MatchId))
                || (!string.IsNullOrEmpty(clip.TrackedMatchId) && trackedIds.Contains(clip.TrackedMatchId));
            if (!linked) continue;
            clip.MediaUrl = MediaUrl(clip.Id);
            result.Add(clip);
        }

        var visible = ClipCollectionHelper.CollapseDuplicates(result);
        ApplyReviewFlags(visible);
        return visible
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(c => TryParseUtc(c.RecordedAtUtc) ?? TryParseUtc(c.ModifiedAtUtc) ?? DateTime.MinValue)
            .ToList();
    }

    private static bool TryGetSessionRange(SessionRecord session, IEnumerable<ClipTarget> targets, out DateTime start, out DateTime end)
    {
        start = default;
        end = default;
        var sessionStart = TryParseUtc(session.StartedAtUtc);
        if (!sessionStart.HasValue) return false;
        start = sessionStart.Value;
        var sessionEnd = TryParseUtc(session.EndedAtUtc);
        if (!sessionEnd.HasValue || sessionEnd.Value < sessionStart.Value)
        {
            sessionEnd = string.Equals(session.Status, "active", StringComparison.OrdinalIgnoreCase)
                ? DateTime.UtcNow
                : targets.Where(t => string.Equals(t.SessionId, session.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.End)
                    .DefaultIfEmpty(sessionStart.Value)
                    .Max();
        }
        end = sessionEnd.Value < start ? start : sessionEnd.Value;
        return true;
    }

    // ---------- Targets ----------

    private List<ClipTarget> BuildTargets()
        => BuildTargets(null, out _, out _);

    private List<ClipTarget> BuildTargets(string? sessionFilter, out HashSet<string> archivedIds, out HashSet<string> trackedIds)
    {
        archivedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        trackedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sessions = _db.GetSessions()
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var matches = _db.GetMatches();
        var archivedHashes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ClipTarget>();

        foreach (var match in matches)
        {
            if (!string.IsNullOrWhiteSpace(match.SessionId))
            {
                if (!string.IsNullOrWhiteSpace(match.FileHash))
                {
                    if (!archivedHashes.TryGetValue(match.SessionId!, out var hashes))
                        archivedHashes[match.SessionId!] = hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    hashes.Add(match.FileHash);
                }
            }
            if (!string.IsNullOrWhiteSpace(sessionFilter) &&
                !string.Equals(match.SessionId, sessionFilter, StringComparison.OrdinalIgnoreCase)) continue;
            archivedIds.Add(match.Id);

            var range = ResolveMatchRange(match);
            if (range == null) continue;
            var sessionName = !string.IsNullOrWhiteSpace(match.SessionName)
                ? match.SessionName
                : match.SessionId != null && sessions.TryGetValue(match.SessionId, out var ms) ? ms.Name : string.Empty;
            var label = string.IsNullOrWhiteSpace(match.Label) ? "Match" : match.Label;
            list.Add(new ClipTarget
            {
                MatchId = match.Id,
                SessionId = match.SessionId,
                SessionName = sessionName,
                Label = label,
                CombinedLabel = string.IsNullOrWhiteSpace(sessionName) ? label : $"{label} · {sessionName}",
                Start = range.Value.Start,
                End = range.Value.End
            });
        }

        foreach (var tracked in _db.GetAllTrackedMatchesForClips())
        {
            if (string.IsNullOrWhiteSpace(tracked.SessionId)) continue;
            if (!string.IsNullOrWhiteSpace(sessionFilter) &&
                !string.Equals(tracked.SessionId, sessionFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(tracked.ExternalId) &&
                archivedHashes.TryGetValue(tracked.SessionId!, out var hashes) &&
                hashes.Contains(tracked.ExternalId)) continue;

            trackedIds.Add(tracked.Id);
            var start = TryParseUtc(tracked.StartedAtUtc);
            if (!start.HasValue) continue;
            var end = TryParseUtc(tracked.EndedAtUtc);
            if (!end.HasValue || end.Value < start.Value)
            {
                // Tracked matches need an exact end time or length; do not guess 25 minutes.
                if (tracked.DurationSeconds is not > 0) continue;
                end = start.Value.AddSeconds(tracked.DurationSeconds.Value);
            }
            var sessionName = sessions.TryGetValue(tracked.SessionId!, out var session) ? session.Name : string.Empty;
            var label = !string.IsNullOrWhiteSpace(tracked.Label)
                ? tracked.Label
                : !string.IsNullOrWhiteSpace(tracked.Map) || !string.IsNullOrWhiteSpace(tracked.Agent)
                    ? string.Join(" · ", new[] { tracked.Map, tracked.Agent }.Where(x => !string.IsNullOrWhiteSpace(x)))
                    : !string.IsNullOrWhiteSpace(tracked.Mode) ? tracked.Mode : "Match";
            list.Add(new ClipTarget
            {
                TrackedMatchId = tracked.Id,
                SessionId = tracked.SessionId,
                SessionName = sessionName,
                Label = label,
                CombinedLabel = string.IsNullOrWhiteSpace(sessionName) ? label : $"{label} · {sessionName}",
                Start = start.Value,
                End = end.Value
            });
        }

        return list;
    }

    /// <summary>
    /// Returns the exact replay time range. It reads the real start time and length from the replay
    /// header when the file exists and refreshes the stored match values. Missing length is never estimated.
    /// </summary>
    private (DateTime Start, DateTime End)? ResolveMatchRange(MatchRecord match)
    {
        var storedStart = TryParseUtc(match.RecordedAtUtc);
        int? storedDuration = match.DurationSeconds is > 0 ? match.DurationSeconds : null;
        var start = storedStart;
        int? duration = storedDuration;

        foreach (var path in new[] { match.ArchivedFilePath, match.OriginalFilePath })
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            var header = ReplayHeaderParser.Parse(path);
            if (!header.IsValid) continue;

            int? mismatch = null;
            DateTime? headerStart = null;
            int? headerDuration = null;

            if (header.RecordedAtUtc.HasValue)
            {
                headerStart = header.RecordedAtUtc.Value.ToUniversalTime();
                start = headerStart;
                if (storedStart.HasValue)
                {
                    var timeDiff = (int)Math.Abs((headerStart.Value - storedStart.Value).TotalSeconds);
                    if (timeDiff >= 120) mismatch = timeDiff;
                }
            }
            if (header.LengthInMs > 0)
            {
                headerDuration = Math.Max(1, (int)Math.Round(header.LengthInMs / 1000.0));
                duration = headerDuration;
                if (storedDuration is > 0)
                {
                    var durationDiff = Math.Abs(headerDuration.Value - storedDuration.Value);
                    if (durationDiff >= 60) mismatch = Math.Max(mismatch ?? 0, durationDiff);
                }
            }

            if (headerStart.HasValue && headerDuration.HasValue && duration.HasValue)
            {
                var exactIso = headerStart.Value.ToUniversalTime().ToString("O");
                if (!string.Equals(match.RecordedAtUtc, exactIso, StringComparison.Ordinal) || match.DurationSeconds != duration)
                    _db.UpdateMatchTiming(match.Id, exactIso, duration);
                if (mismatch.HasValue && mismatch != match.TimingMismatchSeconds)
                    _db.SetMatchTimingMismatch(match.Id, mismatch);
            }
            break;
        }

        if (!start.HasValue || duration is not > 0) return null;
        var end = start.Value.AddSeconds(duration.Value);
        return (start.Value, end);
    }

    /// <summary>Clip time range from the clip's recorded start and length. File time is a point fallback, not an estimated length.</summary>
    private static (DateTime Start, DateTime End, bool IsPoint)? ResolveClipRange(ClipRecord clip)
    {
        var mediaStart = TryParseUtc(clip.RecordedAtUtc);
        if (mediaStart.HasValue)
        {
            if (clip.DurationSeconds is > 0)
                return (mediaStart.Value, mediaStart.Value.AddSeconds(clip.DurationSeconds.Value), false);
            return (mediaStart.Value, mediaStart.Value, true);
        }

        var fallback = TryParseUtc(clip.ModifiedAtUtc) ?? TryParseUtc(clip.CreatedAtUtc);
        if (!fallback.HasValue) return null;
        return (fallback.Value, fallback.Value, true);
    }

    private static bool Overlaps(DateTime targetStart, DateTime targetEnd, (DateTime Start, DateTime End, bool IsPoint) clip)
    {
        if (clip.IsPoint) return clip.Start >= targetStart && clip.Start < targetEnd;
        return clip.Start < targetEnd && clip.End > targetStart;
    }

    private int ApplySuggestions(IEnumerable<ClipRecord> clips)
    {
        int linked = 0;
        foreach (var clip in clips)
        {
            if (clip.LinkExcluded) continue;
            if (clip.NeedsReview) continue;
            if (string.Equals(clip.TimeSource, "file", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId)) continue;
            if (string.IsNullOrEmpty(clip.SuggestedMatchId) && string.IsNullOrEmpty(clip.SuggestedSessionId)) continue;

            if (!string.IsNullOrEmpty(clip.SuggestedTrackedMatchId))
            {
                _db.UpdateClipLink(clip.Id, null, clip.SuggestedSessionId, clip.SuggestedTrackedMatchId, false, "auto");
                ApplySmartMetadataIfEmpty(clip.Id);
                linked++;
            }
            else if (!string.IsNullOrEmpty(clip.SuggestedMatchId) && _db.GetMatchById(clip.SuggestedMatchId) != null)
            {
                _db.UpdateClipLink(clip.Id, clip.SuggestedMatchId, clip.SuggestedSessionId, null, false, "auto");
                ApplySmartMetadataIfEmpty(clip.Id);
                linked++;
            }
            else if (!string.IsNullOrEmpty(clip.SuggestedSessionId))
            {
                _db.UpdateClipLink(clip.Id, null, clip.SuggestedSessionId, null, false, "auto");
                ApplySmartMetadataIfEmpty(clip.Id);
                linked++;
            }
        }
        return linked;
    }

    private static ClipTarget? FindBestTarget(IEnumerable<ClipTarget> targets, (DateTime Start, DateTime End, bool IsPoint) clip)
    {
        return targets
            .Select(t =>
            {
                bool inside = Overlaps(t.Start, t.End, clip);
                var overlapStart = clip.Start > t.Start ? clip.Start : t.Start;
                var overlapEnd = clip.End < t.End ? clip.End : t.End;
                var overlapSeconds = Math.Max(0, (overlapEnd - overlapStart).TotalSeconds);
                var containsStart = clip.Start >= t.Start && clip.Start < t.End;
                var distanceSeconds = Math.Abs((clip.Start - t.Start).TotalSeconds);
                return (Target: t, Inside: inside, ContainsStart: containsStart, Overlap: overlapSeconds, Distance: distanceSeconds);
            })
            .Where(x => x.Inside)
            .OrderByDescending(x => x.ContainsStart)
            .ThenByDescending(x => x.Overlap)
            .ThenBy(x => x.Distance)
            .ThenBy(x => x.Target.Start)
            .Select(x => x.Target)
            .FirstOrDefault();
    }

    private static string MediaUrl(string id) => $"https://nexus-media.local/clip?id={Uri.EscapeDataString(id)}";

    private static DateTime? TryParseUtc(string? s)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToUniversalTime();
        return null;
    }

    private static string StableId(string filePath)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(filePath.ToLowerInvariant()));
        return Convert.ToHexString(bytes[..16]).ToLowerInvariant();
    }
}
