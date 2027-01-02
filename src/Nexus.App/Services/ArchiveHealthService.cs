using System.IO;
using System.Security.Cryptography;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ArchiveIssue
{
    public string Kind { get; set; } = string.Empty; // missing_file | missing_folder | duplicate_entry | orphan_file
    public string? MatchId { get; set; }
    public string? SessionId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Detail { get; set; } = string.Empty;
    public bool CanRelink { get; set; }
    public bool CanRemove { get; set; }
}

public sealed class ArchiveHealthReport
{
    public bool Ok { get; set; }
    public string CheckedAtUtc { get; set; } = string.Empty;
    public string ArchiveFolder { get; set; } = string.Empty;
    public int TotalMatches { get; set; }
    public int ExistingFiles { get; set; }
    public int MissingFiles { get; set; }
    public int MissingFolders { get; set; }
    public int DuplicateEntries { get; set; }
    public int OrphanFiles { get; set; }
    public long ArchiveBytes { get; set; }
    public List<ArchiveIssue> Issues { get; set; } = new();
}

/// <summary>
/// Checks that archived replay files are present and linked correctly, and offers safe repairs:
/// pointing a dead entry to the moved replay file or removing the dead entry with Undo support.
/// Disk files are never deleted by this service.
/// </summary>
public sealed class ArchiveHealthService
{
    private const int MaxOrphanIssueRows = 100;

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;

    public ArchiveHealthService(DatabaseService db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    public ArchiveHealthReport Scan()
    {
        // Manual matches and data-only imports have no replay file. They must not count as missing replays.
        // Keep rows that mention an original file name so duplicate-entry detection still sees them.
        var matches = _db.GetMatches()
            .Where(m => !string.IsNullOrWhiteSpace(m.ArchivedFilePath)
                || !string.IsNullOrWhiteSpace(m.OriginalFilePath)
                || !string.IsNullOrWhiteSpace(m.OriginalFileName))
            .ToList();
        var fileMatches = matches
            .Where(m => !string.IsNullOrWhiteSpace(m.ArchivedFilePath) || !string.IsNullOrWhiteSpace(m.OriginalFilePath))
            .ToList();
        var sessions = _db.GetSessions()
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var archiveFolder = _settings.Current.ArchiveFolder ?? string.Empty;

        var report = new ArchiveHealthReport
        {
            CheckedAtUtc = DateTime.UtcNow.ToString("O"),
            ArchiveFolder = archiveFolder,
            TotalMatches = fileMatches.Count
        };
        var issues = new List<ArchiveIssue>();
        var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var countedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var match in fileMatches)
        {
            var archivedPath = match.ArchivedFilePath ?? string.Empty;
            var normalized = NormalizePath(archivedPath);
            if (!string.IsNullOrEmpty(normalized)) referencedPaths.Add(normalized);

            var exists = !string.IsNullOrWhiteSpace(archivedPath) && File.Exists(archivedPath);
            if (exists)
            {
                report.ExistingFiles++;
                if (countedFiles.Add(normalized))
                {
                    try { report.ArchiveBytes += new FileInfo(archivedPath).Length; }
                    catch { }
                }
                continue;
            }

            report.MissingFiles++;
            var sessionName = !string.IsNullOrWhiteSpace(match.SessionName)
                ? match.SessionName
                : (match.SessionId != null && sessions.TryGetValue(match.SessionId, out var session) ? session.Name : string.Empty);
            var fileName = string.IsNullOrWhiteSpace(archivedPath) ? match.OriginalFileName : Path.GetFileName(archivedPath);
            issues.Add(new ArchiveIssue
            {
                Kind = "missing_file",
                MatchId = match.Id,
                SessionId = match.SessionId,
                Label = match.Label,
                SessionName = sessionName ?? string.Empty,
                FileName = fileName ?? string.Empty,
                Path = archivedPath,
                OriginalPath = match.OriginalFilePath ?? string.Empty,
                Detail = string.IsNullOrWhiteSpace(archivedPath)
                    ? "No archived file path is recorded."
                    : "Archived file was not found.",
                CanRelink = true,
                CanRemove = true
            });
        }

        // Sessions whose archive folder has disappeared but still have match records.
        foreach (var session in sessions.Values)
        {
            if (string.Equals(session.Status, "active", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(session.ArchivePath)) continue;
            if (Directory.Exists(session.ArchivePath)) continue;
            if (!fileMatches.Any(m => string.Equals(m.SessionId, session.Id, StringComparison.OrdinalIgnoreCase))) continue;

            report.MissingFolders++;
            issues.Add(new ArchiveIssue
            {
                Kind = "missing_folder",
                SessionId = session.Id,
                Label = session.Name,
                SessionName = session.Name,
                Path = session.ArchivePath,
                Detail = "Session archive folder was not found.",
                CanRelink = false,
                CanRemove = false
            });
        }

        // Duplicate match entries that point at the same replay hash. Keep the oldest record.
        var duplicateGroups = matches
            .Where(m => !string.IsNullOrWhiteSpace(m.FileHash))
            .GroupBy(m => m.FileHash.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
        foreach (var group in duplicateGroups)
        {
            var ordered = group
                .OrderBy(m => m.CreatedAtUtc ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(m => m.Id, StringComparer.Ordinal)
                .ToList();
            var kept = ordered[0];
            foreach (var duplicate in ordered.Skip(1))
            {
                report.DuplicateEntries++;
                var sessionName = !string.IsNullOrWhiteSpace(duplicate.SessionName)
                    ? duplicate.SessionName
                    : (duplicate.SessionId != null && sessions.TryGetValue(duplicate.SessionId, out var session) ? session.Name : string.Empty);
                issues.Add(new ArchiveIssue
                {
                    Kind = "duplicate_entry",
                    MatchId = duplicate.Id,
                    SessionId = duplicate.SessionId,
                    Label = duplicate.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = string.IsNullOrWhiteSpace(duplicate.ArchivedFilePath) ? duplicate.OriginalFileName : Path.GetFileName(duplicate.ArchivedFilePath),
                    Path = duplicate.ArchivedFilePath ?? string.Empty,
                    OriginalPath = duplicate.OriginalFilePath ?? string.Empty,
                    SizeBytes = duplicate.FileSizeBytes,
                    Detail = $"Same replay file as {kept.Label} ({kept.Id}).",
                    CanRelink = false,
                    CanRemove = true
                });
            }
        }

        // Replay files inside the archive folder that no match record points at.
        if (!string.IsNullOrWhiteSpace(archiveFolder) && Directory.Exists(archiveFolder))
        {
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var file in Directory.EnumerateFiles(archiveFolder, "*.replay", options))
                {
                    var full = NormalizePath(file);
                    if (referencedPaths.Contains(full)) continue;
                    report.OrphanFiles++;
                    if (report.OrphanFiles > MaxOrphanIssueRows) continue;
                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { }
                    issues.Add(new ArchiveIssue
                    {
                        Kind = "orphan_file",
                        Label = Path.GetFileName(file),
                        FileName = Path.GetFileName(file),
                        Path = full,
                        SizeBytes = size,
                        Detail = "Not linked to any match.",
                        CanRelink = false,
                        CanRemove = false
                    });
                }
            }
            catch
            {
                // An unreadable archive folder should not hide the database checks above.
            }
        }

        report.Issues = issues;
        report.Ok = report.MissingFiles == 0 && report.MissingFolders == 0 && report.DuplicateEntries == 0;
        return report;
    }

    /// <summary>Points an existing match entry at the moved replay file and refreshes its size and hash.</summary>
    public bool Relink(string matchId, string newPath)
    {
        if (string.IsNullOrWhiteSpace(matchId))
            throw new InvalidOperationException("Choose a match to relink.");
        var match = _db.GetMatchById(matchId);
        if (match == null)
            throw new InvalidOperationException("Match entry was not found.");
        if (string.IsNullOrWhiteSpace(newPath))
            throw new InvalidOperationException("Choose the moved replay file.");
        var fullPath = Path.GetFullPath(newPath);
        if (!File.Exists(fullPath))
            throw new InvalidOperationException("The chosen replay file was not found.");
        if (!string.Equals(Path.GetExtension(fullPath), ".replay", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a .replay file.");

        var fi = new FileInfo(fullPath);
        string hash;
        using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sha = SHA256.Create())
        {
            hash = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }
        _db.RelinkMatchArchive(matchId, fullPath, fi.Length, hash);
        return true;
    }

    /// <summary>Removes a dead or duplicate match entry with Undo support. Files on disk are not touched.</summary>
    public string? RemoveEntry(string matchId)
    {
        if (string.IsNullOrWhiteSpace(matchId)) return null;
        return _db.DeleteMatch(matchId);
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path); }
        catch { return path.Trim(); }
    }
}
