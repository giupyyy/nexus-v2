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

                    var record = new ClipRecord
                    {
                        Id = StableId(fi.FullName),
                        FileName = fi.Name,
                        FilePath = fi.FullName,
                        FolderGroup = folderGroup,
                        SourceRoot = root,
                        FileSizeBytes = fi.Length,
                        CreatedAtUtc = fi.CreationTimeUtc.ToString("O"),
                        ModifiedAtUtc = fi.LastWriteTimeUtc.ToString("O")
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
            foreach (var clip in clips)
            {
                if (string.IsNullOrEmpty(clip.MatchId) && !string.IsNullOrEmpty(clip.SuggestedMatchId))
                {
                    _db.UpdateClipMetadata(clip.Id, clip.SuggestedMatchId, clip.IsFavorite, clip.Tags, clip.Notes);
                    clip.MatchId = clip.SuggestedMatchId;
                }
            }
            if (clips.Any(c => c.MatchId != null && c.SuggestedMatchId != null && c.MatchId == c.SuggestedMatchId))
                clips = GetAllWithSuggestions();
        }
        return clips;
    }

    public List<ClipRecord> GetAllWithSuggestions()
    {
        var clips = _db.GetClips();
        var matches = _db.GetMatches();
        var windowMinutes = _settings.Current.ClipAutoMatchWindowMinutes;

        var parsedMatches = matches
            .Select(m =>
            {
                var start = DateTime.TryParse(m.RecordedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt)
                    ? dt.ToUniversalTime()
                    : (DateTime?)null;
                var end = start?.AddSeconds(m.DurationSeconds ?? 1500);
                return (Match: m, Start: start, End: end);
            })
            .Where(x => x.Start.HasValue)
            .ToList();

        foreach (var clip in clips)
        {
            clip.MediaUrl = $"https://nexus-media.local/clip?id={Uri.EscapeDataString(clip.Id)}";

            if (!string.IsNullOrEmpty(clip.MatchId) || parsedMatches.Count == 0) continue;

            var clipTime = TryParseUtc(clip.ModifiedAtUtc) ?? TryParseUtc(clip.CreatedAtUtc);
            if (!clipTime.HasValue) continue;

            var best = parsedMatches
                .Select(x =>
                {
                    var s = x.Start!.Value.AddMinutes(-windowMinutes);
                    var e = x.End!.Value.AddMinutes(windowMinutes);
                    bool inside = clipTime.Value >= s && clipTime.Value <= e;
                    var dist = Math.Abs((clipTime.Value - x.Start!.Value).TotalMinutes);
                    return (x.Match, inside, dist);
                })
                .Where(x => x.inside)
                .OrderBy(x => x.dist)
                .FirstOrDefault();

            if (best.Match != null)
            {
                clip.SuggestedMatchId = best.Match.Id;
                clip.SuggestedMatchLabel = $"{best.Match.Label}{(string.IsNullOrEmpty(best.Match.SessionName) ? "" : $" · {best.Match.SessionName}")}";
            }
        }

        return clips;
    }

    public ClipRecord? GetClipById(string id)
    {
        return _db.GetClips().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public void UpdateClip(string id, string? matchId, bool isFavorite, string tags, string notes)
    {
        _db.UpdateClipMetadata(id, string.IsNullOrWhiteSpace(matchId) ? null : matchId, isFavorite, tags, notes);
    }

    public int AutoLinkSuggestedClips()
    {
        var clips = GetAllWithSuggestions();
        int linked = 0;
        foreach (var clip in clips)
        {
            if (string.IsNullOrEmpty(clip.MatchId) && !string.IsNullOrEmpty(clip.SuggestedMatchId))
            {
                _db.UpdateClipMetadata(clip.Id, clip.SuggestedMatchId, clip.IsFavorite, clip.Tags, clip.Notes);
                linked++;
            }
        }
        return linked;
    }

    private static DateTime? TryParseUtc(string s)
    {
        if (DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToUniversalTime();
        return null;
    }

    private static string StableId(string filePath)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(filePath.ToLowerInvariant()));
        return Convert.ToHexString(bytes[..16]).ToLowerInvariant();
    }
}
