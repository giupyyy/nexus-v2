using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ClipLibraryService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".m4v"
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;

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

    public List<ClipRecord> ScanAndRefresh(bool autoLink = false)
    {
        var configuredRoots = _settings.Current.ClipFolders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var folders = configuredRoots.Where(Directory.Exists).ToList();
        var configuredSet = new HashSet<string>(configuredRoots, StringComparer.OrdinalIgnoreCase);
        var scannedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                    .Where(p => SupportedExtensions.Contains(Path.GetExtension(p)))
                    .ToList();
                scannedRoots.Add(root);
            }
            catch
            {
                continue;
            }

            foreach (var filePath in files)
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    existingPaths.Add(fi.FullName);

                    var relative = Path.GetRelativePath(root, fi.FullName);
                    var dirPart = Path.GetDirectoryName(relative);
                    var folderGroup = string.IsNullOrWhiteSpace(dirPart) || dirPart == "."
                        ? rootName
                        : $"{dirPart.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]}";

                    // Read the clip's own recorded time and length from the video container when it provides them.
                    var media = ClipMediaInspector.Inspect(fi.FullName);
                    var record = new ClipRecord
                    {
                        Id = StableId(fi.FullName),
                        FileName = fi.Name,
                        FilePath = fi.FullName,
                        FolderGroup = folderGroup,
                        SourceRoot = root,
                        FileSizeBytes = fi.Length,
                        CreatedAtUtc = fi.CreationTimeUtc.ToString("O"),
                        ModifiedAtUtc = fi.LastWriteTimeUtc.ToString("O"),
                        RecordedAtUtc = media.RecordedAtUtc?.ToUniversalTime().ToString("O"),
                        DurationSeconds = media.DurationSeconds
                    };
                    _db.UpsertClip(record);
                }
                catch
                {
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
        return clips;
    }

    public List<ClipRecord> GetAllWithSuggestions()
    {
        var clips = _db.GetClips();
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

        return clips;
    }

    public ClipRecord? GetClipById(string id)
    {
        return _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public void UpdateClip(string id, string? matchId, bool isFavorite, string tags, string notes, bool unlink = false)
    {
        var existing = _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing == null) return;

        var targetId = string.IsNullOrWhiteSpace(matchId) ? null : matchId.Trim();
        if (targetId == null)
        {
            _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
            if (unlink)
            {
                // Explicit Remove link from the clip editor also removes tracked/session-time links.
                _db.UpdateClipLink(id, null, null, null, true);
            }
            else if (!string.IsNullOrEmpty(existing.TrackedMatchId))
            {
                // The Clips page has no tracked-match choices in its dropdown. Keep a
                // tracked link when the user only edits favorite, tags or notes.
                _db.UpdateClipLink(id, null, existing.SessionId, existing.TrackedMatchId, false);
            }
            else if (string.IsNullOrEmpty(existing.MatchId) && !string.IsNullOrEmpty(existing.SessionId))
            {
                // Session-time links have no match dropdown entry either; keep them on metadata edits.
                _db.UpdateClipLink(id, null, existing.SessionId, null, false);
            }
            else
            {
                // A manual unlink is remembered so auto-linking does not add it back.
                _db.UpdateClipLink(id, null, null, null, true);
            }
            return;
        }

        var archived = _db.GetMatchById(targetId);
        if (archived != null)
        {
            _db.UpdateClipMetadata(id, targetId, isFavorite, tags, notes);
            _db.UpdateClipLink(id, targetId, archived.SessionId, null, false);
            return;
        }

        if (_db.TrackedMatchExists(targetId))
        {
            var sessionId = _db.GetTrackedMatchSessionId(targetId);
            _db.UpdateClipMetadata(id, null, isFavorite, tags, notes);
            _db.UpdateClipLink(id, null, sessionId, targetId, false);
            return;
        }

        _db.UpdateClipMetadata(id, targetId, isFavorite, tags, notes);
        _db.UpdateClipLink(id, targetId, null, null, false);
    }

    public int AutoLinkSuggestedClips()
    {
        var clips = GetAllWithSuggestions();
        return ApplySuggestions(clips);
    }

    /// <summary>
    /// Returns the clips linked to a session (by archived match, tracked match or exact session time).
    /// When autoLink is on, unlinked clips that overlap a replay time or the exact session time are linked first.
    /// </summary>
    public List<ClipRecord> GetSessionClips(string sessionId, bool autoLink = true)
    {
        var result = new List<ClipRecord>();
        if (string.IsNullOrWhiteSpace(sessionId)) return result;
        var session = _db.GetSessionById(sessionId);
        if (session == null) return result;

        var targets = BuildTargets(sessionId, out var archivedIds, out var trackedIds);

        if (autoLink)
        {
            var sessionStart = TryParseUtc(session.StartedAtUtc);
            var sessionEnd = TryParseUtc(session.EndedAtUtc);
            if (sessionStart.HasValue)
            {
                if (!sessionEnd.HasValue || sessionEnd.Value < sessionStart.Value)
                {
                    sessionEnd = string.Equals(session.Status, "active", StringComparison.OrdinalIgnoreCase)
                        ? DateTime.UtcNow
                        : targets.Count > 0 ? targets.Max(t => t.End) : sessionStart.Value;
                }
                if (sessionEnd.Value < sessionStart.Value) sessionEnd = sessionStart.Value;

                foreach (var clip in _db.GetClips())
                {
                    if (clip.LinkExcluded) continue;
                    if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId)) continue;
                    if (!string.IsNullOrEmpty(clip.SessionId)) continue;

                    var clipRange = ResolveClipRange(clip);
                    if (clipRange == null) continue;

                    // Link to the exact replay whose real time range overlaps the clip.
                    var best = FindBestTarget(targets, clipRange.Value);
                    if (best?.TrackedMatchId != null)
                    {
                        _db.UpdateClipLink(clip.Id, null, sessionId, best.TrackedMatchId, false);
                        continue;
                    }
                    if (best?.MatchId != null)
                    {
                        _db.UpdateClipLink(clip.Id, best.MatchId, sessionId, null, false);
                        continue;
                    }

                    // No replay covers the clip. Link to the session only when the clip is inside the real session time.
                    if (Overlaps(sessionStart.Value, sessionEnd.Value, clipRange.Value))
                        _db.UpdateClipLink(clip.Id, null, sessionId, null, false);
                }
            }
        }

        foreach (var clip in _db.GetClips())
        {
            var linked = string.Equals(clip.SessionId, sessionId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(clip.MatchId) && archivedIds.Contains(clip.MatchId))
                || (!string.IsNullOrEmpty(clip.TrackedMatchId) && trackedIds.Contains(clip.TrackedMatchId));
            if (!linked) continue;
            clip.MediaUrl = MediaUrl(clip.Id);
            result.Add(clip);
        }

        return result
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(c => TryParseUtc(c.ModifiedAtUtc) ?? DateTime.MinValue)
            .ToList();
    }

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
        var start = TryParseUtc(match.RecordedAtUtc);
        int? duration = match.DurationSeconds is > 0 ? match.DurationSeconds : null;

        foreach (var path in new[] { match.ArchivedFilePath, match.OriginalFilePath })
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            var header = ReplayHeaderParser.Parse(path);
            if (!header.IsValid) continue;
            if (header.RecordedAtUtc.HasValue)
                start = header.RecordedAtUtc.Value.ToUniversalTime();
            if (header.LengthInMs > 0)
                duration = Math.Max(1, (int)Math.Round(header.LengthInMs / 1000.0));
            if (header.RecordedAtUtc.HasValue && header.LengthInMs > 0 && duration.HasValue)
            {
                var exactIso = header.RecordedAtUtc.Value.ToUniversalTime().ToString("O");
                if (!string.Equals(match.RecordedAtUtc, exactIso, StringComparison.Ordinal) || match.DurationSeconds != duration)
                    _db.UpdateMatchTiming(match.Id, exactIso, duration);
            }
            break;
        }

        if (!start.HasValue || duration is not > 0) return null;
        var end = start.Value.AddSeconds(duration.Value);
        return (start.Value, end);
    }

    /// <summary>Clip time range from the video's recorded start and length. File time is a point fallback, not an estimated length.</summary>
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
            if (!string.IsNullOrEmpty(clip.MatchId) || !string.IsNullOrEmpty(clip.TrackedMatchId)) continue;
            if (string.IsNullOrEmpty(clip.SuggestedMatchId) && string.IsNullOrEmpty(clip.SuggestedSessionId)) continue;

            if (!string.IsNullOrEmpty(clip.SuggestedTrackedMatchId))
            {
                _db.UpdateClipLink(clip.Id, null, clip.SuggestedSessionId, clip.SuggestedTrackedMatchId, false);
                linked++;
            }
            else if (!string.IsNullOrEmpty(clip.SuggestedMatchId) && _db.GetMatchById(clip.SuggestedMatchId) != null)
            {
                _db.UpdateClipLink(clip.Id, clip.SuggestedMatchId, clip.SuggestedSessionId, null, false);
                linked++;
            }
            else if (!string.IsNullOrEmpty(clip.SuggestedSessionId))
            {
                _db.UpdateClipLink(clip.Id, null, clip.SuggestedSessionId, null, false);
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
